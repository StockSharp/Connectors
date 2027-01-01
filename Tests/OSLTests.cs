namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.OSL;

/// <summary>Exercises OSL ProTrade requests without contacting a private account.</summary>
[TestClass]
[CLSCompliant(false)]
public class OSLTests : BaseTestClass
{
	private static readonly SecurityId _btc = new() { SecurityCode = "BTCUSD", BoardCode = "OSL" };

	private sealed class Exchange : HttpMessageHandler
	{
		public readonly List<(HttpMethod Method, string Path, JObject Body)> Requests = [];
		public bool Reject { get; set; }
		public bool Filled { get; set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			if (request.RequestUri.Host != "trade-hk.osl.com" || request.RequestUri.Scheme != "https")
				throw new InvalidOperationException("Unexpected trading venue.");

			var path = request.RequestUri.PathAndQuery;
			var raw = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
			var body = raw.Length == 0 ? null : JObject.Parse(raw);
			Requests.Add((request.Method, path, body));

			static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

			if (path == "/api/v5/symbols")
			{
				if (request.Headers.Any(h => h.Key.StartsWith("api-", StringComparison.OrdinalIgnoreCase)))
					throw new InvalidOperationException("Authenticated public request.");
				return Reply("""
					[{"symbol":"BTCUSD","baseAsset":"BTC","quoteAsset":"USD","status":"1","retailAvailable":true,"piAvailable":true,"tickSize":"0.1","stepSize":"0.001"},
					 {"symbol":"ETHUSD","status":"1","retailAvailable":false,"piAvailable":true},
					 {"symbol":"OLDUSD","status":"0","retailAvailable":true,"piAvailable":true}]
					""");
			}

			var expires = request.Headers.GetValues("api-expires").Single();
			var bytes = Encoding.UTF8.GetBytes($"{request.Method}{path}{expires}{raw}");
			var expected = Convert.ToBase64String(HMACSHA512.HashData(new byte[] { 1, 2, 3 }, bytes));
			if (request.Headers.GetValues("api-key").Single() != "test" ||
				request.Headers.GetValues("api-signature").Single() != expected ||
				Math.Abs(long.Parse(expires) - (long)DateTime.UtcNow.ToUnix() - 15) > 3)
				throw new InvalidOperationException("Invalid signed request.");

			if (Reject)
				return new(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":{"message":"Denied"}}""") };

			const string active = """{"orderId":"701","clientOrderId":"c1","symbol":"BTCUSD","side":"BUY","type":"LIMIT","price":"43000","origQty":"2","executedQty":"0","status":"NEW","updateTime":"1798788100000"}""";
			const string filled = """{"orderId":"701","clientOrderId":"c1","symbol":"BTCUSD","side":"BUY","orderType":"LIMIT","price":"43000","quantity":"2","executedQty":"2","status":"FILLED","updateTime":"1798788110000"}""";
			return Reply(request.RequestUri.AbsolutePath switch
			{
				"/api/v5/user/balance" => """[{"asset":"BTC","total":"3.5","available":"2.2","updateTime":"1798788100000"}]""",
				"/api/v5/order" when request.Method == HttpMethod.Delete => active.Replace("NEW", "CANCELED"),
				"/api/v5/order" when request.Method == HttpMethod.Post && (string)body["type"] == "MARKET" => filled.Replace("LIMIT", "MARKET"),
				"/api/v5/order" when (string)body?["side"] == "SELL" => active.Replace("BUY", "SELL"),
				"/api/v5/order" => Filled ? filled : active,
				"/api/v5/active-orders" => Filled ? "[]" : $"[{active}]",
				"/api/v5/order/history" => Filled ? $"[{filled}]" : "[]",
				"/api/v5/trades" => Filled ? """[{"id":"7","orderId":"701","symbol":"BTCUSD","tradeId":"999","side":"BUY","qty":"2","price":"42999","feeAsset":"USD","transactFee":"-0.7","transactTime":"1798788110000"}]""" : "[]",
				_ => throw new InvalidOperationException(path),
			});
		}
	}

	private sealed class Session : IDisposable
	{
		public readonly Exchange Venue = new();
		public readonly OSLMessageAdapter Adapter;
		public readonly List<Message> Output = [];

		public Session(bool credentials = true)
		{
			Adapter = new(new IncrementalIdGenerator(), Venue);
			if (credentials)
			{
				Adapter.Key = "test".Secure();
				Adapter.Secret = "AQID".Secure();
			}
			Adapter.NewOutMessageAsync += (message, _) =>
			{
				Output.Add(message);
				return default;
			};
		}

		public void Dispose() => Adapter.Dispose();
	}

	private static OrderRegisterMessage Buy(OrderTypes type = OrderTypes.Limit) => new()
	{
		TransactionId = 101,
		SecurityId = _btc,
		Volume = 2,
		Price = type == OrderTypes.Limit ? 43000 : 0,
		Side = Sides.Buy,
		OrderType = type,
		UserOrderId = "c1",
	};

	/// <summary>Reloading a Global profile never sends its credentials to ProTrade.</summary>
	[TestMethod]
	public async Task GlobalProfileOnlyMakesPublicRequests()
	{
		using var s = new Session(false);
		var profile = await s.Adapter.SaveAsync(CancellationToken);
		profile.Set("Key", "test".Secure()).Set("Secret", "AQID".Secure());
		await s.Adapter.LoadAsync(profile, CancellationToken);
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new SecurityLookupMessage { TransactionId = 12 }, CancellationToken);
		AreEqual(_btc, s.Output.OfType<SecurityMessage>().Single().SecurityId);
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		IsNotNull(s.Output.OfType<ExecutionMessage>().Single().Error);
		AreEqual("/api/v5/symbols", s.Venue.Requests.Single().Path);
	}

	[TestMethod]
	[DataRow(false, 1)]
	[DataRow(true, 2)]
	public async Task SymbolsRespectAccountTypeAndStatus(bool professional, int count)
	{
		using var s = new Session(false);
		s.Adapter.IsProfessional = professional;
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new SecurityLookupMessage { TransactionId = 12 }, CancellationToken);
		var securities = s.Output.OfType<SecurityMessage>().ToArray();
		AreEqual(count, securities.Length);
		AreEqual(0.1m, securities.Single(x => x.SecurityId == _btc).PriceStep);
		IsTrue(securities.All(x => x.SecurityId.BoardCode == "OSL" && x.SecurityId.SecurityCode != "OLDUSD"));
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		IsTrue(s.Venue.Requests.All(x => x.Path == "/api/v5/symbols"));
		IsTrue(s.Output.OfType<ExecutionMessage>().Any(x => x.Error != null));
	}

	[TestMethod]
	[DataRow(TimeInForce.PutInQueue, "GTC")]
	[DataRow(TimeInForce.CancelBalance, "IOC")]
	[DataRow(TimeInForce.MatchOrCancel, "FOK")]
	public async Task SignedLimitAndCancel(TimeInForce tif, string wire)
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var buy = Buy();
		buy.TimeInForce = tif;
		await s.Adapter.SendInMessageAsync(buy, CancellationToken);
		var request = s.Venue.Requests.Single(x => x.Method == HttpMethod.Post);
		AreEqual("/api/v5/order", request.Path);
		AreEqual(wire, (string)request.Body["timeInForce"]);
		AreEqual("BUY", (string)request.Body["side"]);
		AreEqual("2", (string)request.Body["quantity"]);
		AreEqual("43000", (string)request.Body["price"]);
		AreEqual("c1", (string)request.Body["newClientOrderId"]);
		AreEqual(OrderStates.Active, s.Output.OfType<ExecutionMessage>().Single().OrderState);

		await s.Adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 102, OriginalTransactionId = 101, SecurityId = _btc,
		}, CancellationToken);
		var cancel = s.Venue.Requests.Single(x => x.Method == HttpMethod.Delete);
		AreEqual("701", (string)cancel.Body["orderId"]);
		var done = s.Output.OfType<ExecutionMessage>().Last();
		AreEqual(OrderStates.Done, done.OrderState);
		AreEqual(102L, done.OriginalTransactionId);
		AreEqual(2m, done.Balance);
	}

	[TestMethod]
	public async Task MarketUsesBaseQuantityAndNoPrice()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(Buy(OrderTypes.Market), CancellationToken);
		var body = s.Venue.Requests.Single(x => x.Method == HttpMethod.Post).Body;
		AreEqual("MARKET", (string)body["type"]);
		AreEqual("2", (string)body["quantity"]);
		IsTrue(body["price"] is null && body["amount"] is null && body["timeInForce"] is null);
		AreEqual(OrderStates.Done, s.Output.OfType<ExecutionMessage>().Single().OrderState);
	}

	[TestMethod]
	[DataRow("BTCUSD", "OTHER")]
	[DataRow("ETHUSD", "OSL")]
	[DataRow("OLDUSD", "OSL")]
	public async Task RejectUnavailableSymbolBeforeSending(string code, string board)
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var order = Buy();
		order.SecurityId = new() { SecurityCode = code, BoardCode = board };
		await s.Adapter.SendInMessageAsync(order, CancellationToken);
		IsFalse(s.Venue.Requests.Any(x => x.Method == HttpMethod.Post));
		IsTrue(s.Output.OfType<ExecutionMessage>().Any(x => x.Error != null));
	}

	[TestMethod]
	public async Task DeniedOrderIsNotRetried()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		s.Venue.Reject = true;
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		AreEqual(1, s.Venue.Requests.Count(x => x.Method == HttpMethod.Post));
		IsTrue(s.Output.OfType<ExecutionMessage>().Single().Error != null);
	}

	[TestMethod]
	public async Task BalanceAndFillsAreCorrelatedAndNotRepeated()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new PortfolioLookupMessage { TransactionId = 40, IsSubscribe = true }, CancellationToken);
		var balance = s.Output.OfType<PositionChangeMessage>().Single();
		AreEqual("OSL_" + s.Adapter.Key.ToId(), balance.PortfolioName);
		AreEqual("OSL", balance.SecurityId.BoardCode);
		AreEqual(2.2m, balance.Changes[PositionChangeTypes.CurrentValue]);
		AreEqual(1.3m, balance.Changes[PositionChangeTypes.BlockedValue]);
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new OrderStatusMessage { TransactionId = 50, IsSubscribe = true }, CancellationToken);
		s.Venue.Filled = true;
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		var fill = s.Output.OfType<ExecutionMessage>().Single(x => x.TradePrice != null);
		AreEqual(701L, fill.OrderId);
		AreEqual(101L, fill.TransactionId);
		AreEqual(50L, fill.OriginalTransactionId);
		AreEqual(42999m, fill.TradePrice);
		IsTrue(s.Output.OfType<ExecutionMessage>().Any(x => x.OrderState == OrderStates.Done && x.Balance == 0));
	}

	[TestMethod]
	public async Task SellPostOnlyAndCancelByExchangeId()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var sell = Buy();
		sell.PostOnly = true;
		sell.Side = Sides.Sell;
		await s.Adapter.SendInMessageAsync(sell, CancellationToken);
		var order = s.Venue.Requests.Single(x => x.Method == HttpMethod.Post);
		AreEqual("SELL", (string)order.Body["side"]);
		AreEqual("POST_ONLY", (string)order.Body["timeInForce"]);
		AreEqual(Sides.Sell, s.Output.OfType<ExecutionMessage>().Single().Side);

		await s.Adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 102, SecurityId = _btc, OrderId = 701,
		}, CancellationToken);
		AreEqual("701", (string)s.Venue.Requests.Single(x => x.Method == HttpMethod.Delete).Body["orderId"]);
	}

	[TestMethod]
	public async Task TransactionLogCanBeUnsubscribed()
	{
		using var s = new Session();
		IsTrue(s.Adapter.IsSupportTransactionLog);
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new OrderStatusMessage { TransactionId = 20, IsSubscribe = true }, CancellationToken);
		IsTrue(s.Output.OfType<ExecutionMessage>().Any(x => x.OrderId == 701));
		await s.Adapter.SendInMessageAsync(new OrderStatusMessage { TransactionId = 21, OriginalTransactionId = 20 }, CancellationToken);
		var count = s.Venue.Requests.Count;
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		AreEqual(count, s.Venue.Requests.Count);
	}

	[TestMethod]
	public async Task SpecificOrderLookupDoesNotLeakAnotherOrderOrItsFills()
	{
		using var s = new Session();
		s.Venue.Filled = true;
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new OrderStatusMessage
		{
			TransactionId = 23, IsSubscribe = true, SecurityId = _btc, OrderId = 702,
		}, CancellationToken);
		IsTrue(s.Venue.Requests.Any(x => x.Path.Contains("orderId=702")));
		IsFalse(s.Output.OfType<ExecutionMessage>().Any());
	}

	[TestMethod]
	public async Task RejectConflictingOrderIdentifiers()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 102, OriginalTransactionId = 101, OrderId = 999, SecurityId = _btc,
		}, CancellationToken);
		IsFalse(s.Venue.Requests.Any(x => x.Method == HttpMethod.Delete));
		IsTrue(s.Output.OfType<ExecutionMessage>().Last().Error != null);
	}

	[TestMethod]
	public async Task InvalidOrderParametersAreNotSilentlyDropped()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var order = Buy();
		order.TimeInForce = TimeInForce.CancelBalance;
		order.PostOnly = true;
		await s.Adapter.SendInMessageAsync(order, CancellationToken);
		IsFalse(s.Venue.Requests.Any(x => x.Method == HttpMethod.Post));
		IsTrue(s.Output.OfType<ExecutionMessage>().Single().Error != null);
	}
}
