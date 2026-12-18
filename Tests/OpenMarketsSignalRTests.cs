namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.OpenMarkets;

using Validator = System.ComponentModel.DataAnnotations.Validator;

using static SignalRTestServer;

[TestClass]
public class OpenMarketsSignalRTests : BaseTestClass
{
	private static readonly SecurityId _security = new() { SecurityCode = "BHP", BoardCode = BoardCodes.Asx };

	private sealed class MarketHub : Hub
	{
		public Task SubscribeToQuoteUpdates(string source) => Subscribe(source, "quotes");
		public Task SubscribeToTradeUpdates(string source) => Subscribe(source, "trades");

		private Task Subscribe(string source, string channel)
		{
			if (source != "TM" || !Context.Items.TryAdd(channel, true))
				throw new HubException("Invalid or duplicate market subscription.");

			return Groups.AddToGroupAsync(Context.ConnectionId, channel);
		}
	}

	private sealed class OmsHub : Hub
	{
		public Task SubscribeToOrderUpdates() => Subscribe("orders");
		public Task SubscribeToTradeUpdates() => Subscribe("trades");
		public Task SubscribeToPortfolioPositionUpdates() => Subscribe("positions");
		public Task SubscribeToPortfolioCashDetailUpdates() => Subscribe("cash");

		private Task Subscribe(string channel)
		{
			if (!Context.Items.TryAdd(channel, true))
				throw new HubException("Duplicate OMS subscription.");

			return Groups.AddToGroupAsync(Context.ConnectionId, channel);
		}
	}

	private static WebApplication CreateServer()
	{
		var app = Create(messagePack: true);
		app.Use(async (context, next) =>
		{
			var path = context.Request.Path;
			var scope = path.StartsWithSegments("/market") ? "md-streams-api"
				: path.StartsWithSegments("/oms") ? "oms-streams-api"
				: path.StartsWithSegments("/data") ? "market-data-api" : "oms-api";

			if (path != "/connect/token" && context.Request.Headers.Authorization != $"Bearer {scope}-token")
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			else
				await next(context);
		});

		app.MapPost("/connect/token", async (HttpRequest request) =>
		{
			var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
			if (request.Headers.Authorization != "Basic " + Convert.ToBase64String("key:secret"u8) || form["grant_type"] != "client_credentials")
				return Results.Unauthorized();

			return Results.Json(new { access_token = form["scope"] + "-token", expires_in = 3600 });
		});

		app.MapGet("/accounts/v1", () => new[] { new { accountCode = "A1" } });
		app.MapGet("/accounts/portfoliolinks/v1", () => Array.Empty<object>());
		app.MapGet("/orders/by-account/A1/v4", () => Array.Empty<object>());
		app.MapGet("/trades/by-account/A1/v1", () => Array.Empty<object>());
		app.MapPost("/data/securities/information/v2", () => new[] { new { priceMultiplier = 0.01m } });
		app.MapPost("/data/pricing/quotes/v3", () => new { quotes = Array.Empty<object>() });
		app.MapHub<MarketHub>("/market");
		app.MapHub<OmsHub>("/oms");
		return app;
	}

	private static OpenMarketsMessageAdapter CreateAdapter(WebApplication app)
	{
		var url = app.Urls.Single();
		return new(new IncrementalIdGenerator())
		{
			Key = "key".Secure(),
			Secret = "secret".Secure(),
			IdentityEndpoint = url + "/",
			OmsEndpoint = url + "/",
			MarketDataEndpoint = url + "/data/",
			MarketStreamEndpoint = url + "/market",
			OmsStreamEndpoint = url + "/oms",
		};
	}

	[TestMethod]
	public void EndpointOverridesAreOptional()
	{
		using var adapter = new OpenMarketsMessageAdapter(new IncrementalIdGenerator()) { Key = "key".Secure(), Secret = "secret".Secure() };
		Validator.ValidateObject(adapter, new(adapter), true);
	}

	[TestMethod]
	public async Task RejectedSubscriptionDoesNotReceiveUpdatesAfterRetry()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(Timeout, CancellationToken);

		adapter.DataSource = "rejected";
		Task<long> Subscribe() => harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Ticks }, CancellationToken);
		await ThrowsAsync<HubException>(() => Subscribe());

		adapter.DataSource = "TM";
		var id = await Subscribe();
		var reader = harness.CreateReader();
		await app.Clients<MarketHub>().Group("trades").SendAsync("TradesUpdated", new Dictionary<string, object>[]
		{
			new() { ["securityCode"] = "BHP", ["exchange"] = "ASX", ["tradeNumber"] = 78L, ["price"] = 4215m, ["tradeVolume"] = 1.5m },
		}, CancellationToken);
		var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(id, trade.OriginalTransactionId);
		await harness.DisconnectAsync(Timeout, CancellationToken);
	}

	[TestMethod]
	public async Task QuotesAndTradesUseMarketScopeAndRestoreAfterReconnect()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.RemoveTransactionalSupport();
		adapter.Secret = "incorrect".Secure();
		await using var harness = new MarketDataTestHarness(adapter);
		await ThrowsAsync<HttpRequestException>(() => harness.ConnectAsync(Timeout, CancellationToken));
		adapter.Secret = "secret".Secure();
		var market = app.Clients<MarketHub>();

		for (var session = 0; session < 2; session++)
		{
			await harness.ConnectAsync(Timeout, CancellationToken);
			var level1 = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Level1 }, CancellationToken);
			var ticks = await harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = _security, DataType2 = DataType.Ticks }, CancellationToken);

			var reader = harness.CreateReader();
			await market.Group("quotes").SendAsync("QuotesUpdated", new Dictionary<string, object>[]
			{
				new() { ["securityCode"] = "OTHER", ["exchange"] = "ASX", ["bidPrice"] = 1m },
				new() { ["securityCode"] = "BHP", ["exchange"] = "ASX", ["bidPrice"] = 4215m, ["bidVolume"] = 1.125m },
			}, CancellationToken);
			var quote = await reader.WaitAsync<Level1ChangeMessage>(null, Timeout, CancellationToken);
			AreEqual(level1, quote.OriginalTransactionId);
			AreEqual(_security, quote.SecurityId);
			AreEqual(42.15m, (decimal)quote.Changes[Level1Fields.BestBidPrice]);
			AreEqual(1.125m, (decimal)quote.Changes[Level1Fields.BestBidVolume]);

			await market.Group("trades").SendAsync("TradesUpdated", new Dictionary<string, object>[]
			{
				new() { ["securityCode"] = "BHP", ["exchange"] = "ASX", ["tradeNumber"] = 77L, ["price"] = 4216m, ["tradeVolume"] = 0.375m },
			}, CancellationToken);
			var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
			AreEqual(ticks, trade.OriginalTransactionId);
			AreEqual(77L, trade.TradeId);
			AreEqual(42.16m, trade.TradePrice);
			AreEqual(0.375m, trade.TradeVolume);

			await harness.DisconnectAsync(Timeout, CancellationToken);
		}
		AreEqual(0, harness.Errors.Length);
	}

	[TestMethod]
	public async Task OmsRoutesOrdersFillsPositionsAndCashToTheSelectedAccount()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		await using var harness = new MarketDataTestHarness(CreateAdapter(app));
		await harness.ConnectAsync(Timeout, CancellationToken);
		var orders = await harness.SubscribeOnlineAsync(new OrderStatusMessage { PortfolioName = "A1" }, CancellationToken);
		var positions = await harness.SubscribeOnlineAsync(new PortfolioLookupMessage { PortfolioName = "A1" }, CancellationToken);
		var oms = app.Clients<OmsHub>();
		var reader = harness.CreateReader();

		await oms.Group("orders").SendAsync("OrdersUpdated", new Dictionary<string, object>[]
		{
			new() { ["accountCode"] = "OTHER", ["securityCode"] = "BHP", ["orderNumber"] = 11L },
			new()
			{
				["accountCode"] = "A1", ["securityCode"] = "BHP", ["exchange"] = "ASX", ["orderNumber"] = 12L,
				["side"] = "Buy", ["orderState"] = "Active", ["orderVolume"] = 2.5m, ["remainingVolume"] = 2m, ["orderPrice"] = 4215m,
			},
		}, CancellationToken);
		var order = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(orders, order.OriginalTransactionId);
		AreEqual("A1", order.PortfolioName);
		AreEqual(12L, order.OrderId);
		AreEqual(OrderStates.Active, order.OrderState);
		AreEqual(2.5m, order.OrderVolume);
		AreEqual(2m, order.Balance);

		await oms.Group("trades").SendAsync("TradesUpdated", new Dictionary<string, object>[]
		{
			new()
			{
				["accountCode"] = "A1", ["securityCode"] = "BHP", ["orderNumber"] = 12L,
				["tradeNumber"] = 81L, ["tradeVolume"] = 0.5m, ["tradePrice"] = 4215m,
			},
		}, CancellationToken);
		var fill = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(12L, fill.OrderId);
		AreEqual(81L, fill.TradeId);
		AreEqual(0.5m, fill.TradeVolume);
		AreEqual(42.15m, fill.TradePrice);

		await oms.Group("positions").SendAsync("PortfolioPositionsUpdated", new Dictionary<string, object>[]
		{
			new() { ["accountCode"] = "A1", ["securityCode"] = "BHP", ["exchange"] = "ASX", ["actualVolume"] = 3.125m },
		}, CancellationToken);
		var position = await reader.WaitAsync<PositionChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(positions, position.OriginalTransactionId);
		AreEqual(_security, position.SecurityId);
		AreEqual(3.125m, (decimal)position.Changes[PositionChangeTypes.CurrentValue]);

		await oms.Group("cash").SendAsync("PortfolioCashDetailsUpdated", new Dictionary<string, object>[]
		{
			new() { ["accountCode"] = "A1", ["currencyCode"] = "AUD", ["cashBalance"] = 100.25m },
		}, CancellationToken);
		var cash = await reader.WaitAsync<PositionChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(positions, cash.OriginalTransactionId);
		AreEqual(SecurityId.Money, cash.SecurityId);
		AreEqual(100.25m, (decimal)cash.Changes[PositionChangeTypes.CurrentValue]);
		await harness.DisconnectAsync(Timeout, CancellationToken);
		AreEqual(0, harness.Errors.Length);
	}
}
