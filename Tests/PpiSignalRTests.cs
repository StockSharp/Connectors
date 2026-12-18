namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Ppi;

using ValidationResult = System.ComponentModel.DataAnnotations.ValidationResult;
using Validator = System.ComponentModel.DataAnnotations.Validator;

using static SignalRTestServer;

[TestClass]
public class PpiSignalRTests : BaseTestClass
{
	private static readonly SecurityId _security = new() { SecurityCode = "GGAL", BoardCode = "BYMA" };

	private sealed class MarketHub : Hub
	{
		public Task MarketDataSubscribe(JsonElement instrument)
		{
			if (instrument.GetProperty("ticker").GetString() != "GGAL" ||
				instrument.GetProperty("type").GetString() != "ACCIONES" ||
				instrument.GetProperty("settlement").GetString() != "A-24HS" ||
				!Context.Items.TryAdd("GGAL", true))
				throw new HubException("Invalid or duplicate market subscription.");

			return Groups.AddToGroupAsync(Context.ConnectionId, "active");
		}
	}

	private sealed class AccountHub : Hub
	{
		public Task AccountDataSubscribe(string account)
		{
			if (account != "123" || !Context.Items.TryAdd(account, true))
				throw new HubException("Invalid or duplicate account subscription.");

			return Groups.AddToGroupAsync(Context.ConnectionId, "active");
		}
	}

	private static WebApplication CreateServer()
	{
		var app = Create();
		app.Use(async (context, next) =>
		{
			if (context.Request.Path != "/api/1.0/Account/LoginApi" && context.Request.Headers.Authorization != "Bearer session-token")
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			else
				await next(context);
		});

		var api = app.MapGroup("/api/1.0");
		api.MapPost("/Account/LoginApi", (HttpRequest request) =>
			request.Headers["ApiKey"] == "key" && request.Headers["ApiSecret"] == "secret" &&
			request.Headers["AuthorizedClient"] == "test-client" && request.Headers["ClientKey"] == "client-key"
				? Results.Json(new { accessToken = "session-token", expires = 3600 })
				: Results.Unauthorized());
		api.MapGet("/Account/Accounts", () => new[] { new { accountNumber = "123" } });
		api.MapGet("/MarketData/SearchInstrument", () => new[] { new { ticker = "GGAL", type = "ACCIONES", market = "BYMA" } });
		api.MapGet("/MarketData/Current", () => new { price = 51.25m });
		api.MapGet("/MarketData/Book", () => new { bids = new[] { new { price = 51m, quantity = 1.5m } } });
		api.MapGet("/MarketData/Intraday", () => Array.Empty<object>());
		api.MapGet("/Order/Detail", (string accountNumber, long orderID) =>
			accountNumber == "123" && orderID == 17
				? Results.Json(new
				{
					id = orderID, ticker = "GGAL", instrumentType = "ACCIONES", settlement = "A-24HS",
					operation = "COMPRA", status = "PARCIAL", quantity = 2.5m, price = 51.25m,
				})
				: Results.NotFound());

		app.MapHub<MarketHub>("/live/MarketData");
		app.MapHub<AccountHub>("/live/Account");
		return app;
	}

	private static PpiMessageAdapter CreateAdapter(WebApplication app)
	{
		var url = app.Urls.Single();
		return new(new IncrementalIdGenerator())
		{
			Key = "key".Secure(),
			Secret = "secret".Secure(),
			AuthorizedClient = "test-client",
			ClientKey = "client-key".Secure(),
			RestAddress = new(url + "/api"),
			RealtimeAddress = new(url + "/live"),
		};
	}

	[TestMethod]
	public void RealtimeAddressIsRequiredForTheSelectedEnvironment()
	{
		using var adapter = new PpiMessageAdapter(new IncrementalIdGenerator())
		{
			Key = "key".Secure(),
			Secret = "secret".Secure(),
			RealtimeAddress = null,
		};

		var errors = new List<ValidationResult>();
		Validator.TryValidateObject(adapter, new(adapter), errors, true);
		AreEqual(nameof(adapter.RealtimeAddress), errors.SelectMany(e => e.MemberNames).SingleOrDefault());
		adapter.IsDemo = true;
		Validator.ValidateObject(adapter, new(adapter), true);
	}

	[TestMethod]
	public async Task OneMarketSubscriptionDeliversPricesDepthAndTrades()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(Timeout, CancellationToken);
		var reader = harness.CreateReader();
		var level1 = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Level1 }, CancellationToken);
		var first = await reader.WaitAsync<Level1ChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(51.25m, (decimal)first.Changes[Level1Fields.LastTradePrice]);

		var depth = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.MarketDepth, MaxDepth = 1 }, CancellationToken);
		var snapshot = await reader.WaitAsync<QuoteChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(1.5m, snapshot.Bids.Single().Volume);
		var ticks = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Ticks }, CancellationToken);

		var market = app.Clients<MarketHub>().Group("active");
		await market.SendAsync("marketdata", """{"Ticker":"GGAL","Settlement":"OTHER","Bids":[]}""", CancellationToken);
		await market.SendAsync("marketdata", """{"Ticker":"GGAL","Type":"ACCIONES","Settlement":"A-24HS","Bids":[{"Price":51.1,"Quantity":0.25},{"Price":51.2,"Quantity":0.125}]}""", CancellationToken);
		var change = await reader.WaitAsync<Level1ChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(level1, change.OriginalTransactionId);
		AreEqual(51.2m, (decimal)change.Changes[Level1Fields.BestBidPrice]);
		var book = await reader.WaitAsync<QuoteChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(depth, book.OriginalTransactionId);
		AreEqual(0.125m, book.Bids.Single().Volume);

		await market.SendAsync("marketdata", """{"Ticker":"GGAL","Trade":true,"Price":51.375,"VolumeAmount":0.125,"Date":"2026-01-19T15:00:00Z"}""", CancellationToken);
		var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(ticks, trade.OriginalTransactionId);
		AreEqual(51.375m, trade.TradePrice);
		AreEqual(0.125m, trade.TradeVolume);

		await harness.DisconnectAsync(Timeout, CancellationToken);
		AreEqual(0, harness.Errors.Length);
	}

	[TestMethod]
	public async Task RejectedLoginCanBeRetriedAndPartialFillsUseOnlyTheNewQuantity()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.Secret = "wrong".Secure();
		await using var harness = new MarketDataTestHarness(adapter);
		var reader = harness.CreateReader();
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var rejected = await reader.WaitAsync<ConnectMessage>(null, Timeout, CancellationToken);
		IsTrue(rejected.Error is HttpRequestException, rejected.Error?.ToString());

		adapter.Secret = "secret".Secure();
		await harness.ConnectAsync(Timeout, CancellationToken);
		var account = app.Clients<AccountHub>().Group("active");
		await account.SendAsync("account", """{"Type":"OrderNotification","OrderId":"17","QuantityExecuted":0.375}""", CancellationToken);
		var order = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(17L, order.OrderId);
		AreEqual("123", order.PortfolioName);
		AreEqual(OrderStates.Active, order.OrderState);
		AreEqual(2.125m, order.Balance);
		var fill = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(0.375m, fill.TradeVolume);

		await account.SendAsync("account", """{"Type":"OrderNotification","OrderId":"17","QuantityExecuted":0.5}""", CancellationToken);
		var next = await reader.WaitAsync<ExecutionMessage>(m => m.TradeVolume != null, Timeout, CancellationToken);
		AreEqual(0.125m, next.TradeVolume);
		AreEqual(51.25m, next.TradePrice);
		await harness.DisconnectAsync(Timeout, CancellationToken);
		AreEqual(0, harness.Errors.Length);
	}

	[TestMethod]
	public async Task InvalidPayloadsAreReportedAndReconnectDropsPreviousSubscriptions()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		await using var harness = new MarketDataTestHarness(CreateAdapter(app));
		var market = app.Clients<MarketHub>().Group("active");
		for (var session = 0; session < 2; session++)
		{
			await harness.ConnectAsync(Timeout, CancellationToken);
			var ticks = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Ticks }, CancellationToken);
			var reader = harness.CreateReader();

			await market.SendAsync("marketdata", "{", CancellationToken);
			var error = await reader.WaitAsync<ErrorMessage>(null, Timeout, CancellationToken);
			IsTrue(error.Error is InvalidDataException, error.Error?.ToString());
			await app.Clients<AccountHub>().Group("active").SendAsync("account", "{", CancellationToken);
			error = await reader.WaitAsync<ErrorMessage>(null, Timeout, CancellationToken);
			IsTrue(error.Error is InvalidDataException, error.Error?.ToString());

			await market.SendAsync("marketdata", JsonSerializer.Serialize(new { Ticker = "GGAL", Trade = true, Price = 51 + session, VolumeAmount = 0.125m }), CancellationToken);
			var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
			AreEqual(ticks, trade.OriginalTransactionId);
			await harness.DisconnectAsync(Timeout, CancellationToken);
		}
	}
}
