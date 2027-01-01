namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Chaos.NaCl;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Localization;
using StockSharp.Messages;
using StockSharp.RobinhoodCrypto;

using DisplayAttribute = System.ComponentModel.DataAnnotations.DisplayAttribute;

/// <summary>Verifies Robinhood Crypto requests, permissions and trading events without a live account.</summary>
[TestClass]
public class RobinhoodCryptoTests : BaseTestClass
{
	private const string _orderId = "dacdfba4-092c-471f-b91a-90638c346012";
	private const string _clientId = "1084849c-ebdc-4ed0-9ca7-9e0637ecb306";
	private static readonly SecurityId _btc = new() { BoardCode = "ROBINHOODCRYPTO", SecurityCode = "BTC-USD" };

	private sealed class Exchange : HttpMessageHandler
	{
		public readonly List<(HttpMethod Method, string Path, JObject Body)> Requests = [];
		public string Status { get; set; } = "active";
		public bool IsTradable { get; set; } = true;
		public bool IsDenied { get; set; }
		public bool IsFilled { get; set; }
		public string Next { get; set; } = "https://trading.robinhood.com/api/v2/crypto/trading/trading_pairs/?cursor=a%2Bb";

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var path = request.RequestUri.PathAndQuery;
			var raw = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
			var body = raw.Length == 0 ? null : JObject.Parse(raw);
			var timestamp = request.Headers.GetValues("x-timestamp").Single();
			var bytes = Encoding.UTF8.GetBytes($"test{timestamp}{path}{request.Method}{raw}");
			var publicKey = Ed25519.PublicKeyFromSeed(new byte[32]);
			if (request.RequestUri.GetLeftPart(UriPartial.Authority) != "https://trading.robinhood.com" ||
				request.Headers.GetValues("x-api-key").Single() != "test" ||
				Math.Abs(long.Parse(timestamp) - DateTime.UtcNow.ToUnix()) > 10 ||
				!Ed25519.Verify(request.Headers.GetValues("x-signature").Single().Base64(), bytes, publicKey))
				throw new InvalidOperationException("Invalid signed request.");

			Requests.Add((request.Method, path, body));
			if (IsDenied && request.Method == HttpMethod.Post)
				return new(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };

			const string active = """
				{"id":"dacdfba4-092c-471f-b91a-90638c346012","account_number":"001","symbol":"BTC-USD",
				 "client_order_id":"1084849c-ebdc-4ed0-9ca7-9e0637ecb306","state":"open","type":"limit","side":"buy",
				 "filled_asset_quantity":0,"limit_order_config":{"asset_quantity":0.1,"limit_price":1000},
				 "updated_at":"2026-03-20T13:00:00Z","executions":[]}
				""";
			var filled = active.Replace("\"open\"", "\"filled\"").Replace("quantity\":0,", "quantity\":0.1,")
				.Replace("13:00:00", "13:01:00").Replace("[]", """[{"effective_price":"995","quantity":"0.1","timestamp":"2026-03-20T13:01:00Z"}]""");
			var json = path switch
			{
				"/api/v2/crypto/trading/accounts/" =>
					$$"""{"results":[{"account_number":"001","status":"{{Status}}","is_api_tradable":{{IsTradable.ToString().ToLowerInvariant()}},"buying_power":"125.23","buying_power_currency":"USD"}]}""",
				"/api/v2/crypto/trading/holdings/?account_number=001" =>
					"""{"results":[{"account_number":"001","asset_code":"BTC","total_quantity":"3.5","quantity_available_for_trading":"3.2"}]}""",
				"/api/v2/crypto/trading/trading_pairs/" =>
					$$"""{"next":"{{Next}}","results":[{"symbol":"BTC-USD","asset_code":"BTC","quote_code":"USD","asset_increment":"0.00000001","quote_increment":"0.01","is_api_tradable":true}]}""",
				"/api/v2/crypto/trading/trading_pairs/?cursor=a%2Bb" =>
					"""{"results":[{"symbol":"ETH-USD","asset_code":"ETH","quote_code":"USD","is_api_tradable":false}]}""",
				"/api/v2/crypto/marketdata/best_bid_ask/?symbol=BTC-USD" =>
					"""{"results":[{"symbol":"BTC-USD","bid":1000.45,"ask":1001.56}]}""",
				"/api/v2/crypto/trading/orders/?account_number=001" when request.Method == HttpMethod.Post =>
					(string)body["type"] == "market" ? active.Replace("limit", "market") : active,
				"/api/v2/crypto/trading/orders/" + _orderId + "/cancel/" when request.Method == HttpMethod.Post && raw == "" =>
					active.Replace("open", "canceled"),
				_ when request.Method == HttpMethod.Get && path.StartsWith("/api/v2/crypto/trading/orders/?account_number=001") =>
					"{\"results\":[" + (IsFilled ? filled : active) + "]}",
				_ => throw new InvalidOperationException(path),
			};
			return new(HttpStatusCode.OK) { Content = new StringContent(json) };
		}
	}

	private sealed class Session : IDisposable
	{
		public readonly Exchange Venue = new();
		public readonly RobinhoodCryptoMessageAdapter Adapter;
		public readonly List<Message> Output = [];

		public Session()
		{
			Adapter = new(new IncrementalIdGenerator(), Venue) { Key = "test".Secure(), Secret = new byte[32].Base64().Secure() };
			Adapter.NewOutMessageAsync += (message, _) =>
			{
				Output.Add(message);
				return default;
			};
		}

		public void Dispose() => Adapter.Dispose();
	}

	private static OrderRegisterMessage Buy() => new()
	{
		SecurityId = _btc, Side = Sides.Buy, Price = 1000, Volume = 0.1m,
		OrderType = OrderTypes.Limit, PortfolioName = "001", TransactionId = 3, UserOrderId = _clientId,
	};

	/// <summary>Checks the crypto connection name, localized category and description.</summary>
	[TestMethod]
	public void DisplayIdentifiesTheCryptoAccount()
	{
		var attributes = TypeDescriptor.GetAttributes(typeof(RobinhoodCryptoMessageAdapter));
		var display = (DisplayAttribute)attributes[typeof(DisplayAttribute)];
		AreEqual("Robinhood Crypto", display.GetName());
		AreEqual(LocalizedStrings.Cryptocurrency, display.GetGroupName());
		AreEqual(LocalizedStrings.CryptoConnector, display.GetDescription());
	}

	/// <summary>Checks the signatures of paged requests and the end of quote polling after unsubscription.</summary>
	[TestMethod]
	public async Task SignsPaginationAndQuotesAndStopsPollingOnUnsubscribe()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new SecurityLookupMessage { TransactionId = 1 }, CancellationToken);
		var symbols = s.Output.OfType<SecurityMessage>().ToArray();
		AreEqual(2, symbols.Length);
		AreEqual(0.01m, symbols.Single(x => x.SecurityId == _btc).PriceStep);
		AreEqual(0.00000001m, symbols.Single(x => x.SecurityId == _btc).VolumeStep);
		var sub = new MarketDataMessage { TransactionId = 2, IsSubscribe = true, SecurityId = _btc, DataType2 = DataType.Level1 };
		await s.Adapter.SendInMessageAsync(sub, CancellationToken);
		var quote = s.Output.OfType<Level1ChangeMessage>().Single();
		AreEqual(1000.45m, quote.Changes[Level1Fields.BestBidPrice]);
		AreEqual(1001.56m, quote.Changes[Level1Fields.BestAskPrice]);
		sub.IsSubscribe = false;
		sub.OriginalTransactionId = 2;
		sub.TransactionId = 3;
		await s.Adapter.SendInMessageAsync(sub, CancellationToken);
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		AreEqual(1, s.Venue.Requests.Count(r => r.Path.Contains("best_bid_ask")));
	}

	/// <summary>Ensures a rejected pagination link cannot trigger a second signed request.</summary>
	/// <param name="next">Link returned by the first page.</param>
	[TestMethod]
	[DataRow("https://example.invalid/api/v2/crypto/trading/trading_pairs/?cursor=2")]
	[DataRow("https://trading.robinhood.com/api/v2/crypto/trading/accounts/")]
	[DataRow("https://trading.robinhood.com/api/v2/crypto/trading/trading_pairs/")]
	public async Task RejectsUnsafeOrRepeatedPageBeforeSigning(string next)
	{
		using var s = new Session();
		s.Venue.Next = next;
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		IsTrue(s.Output.OfType<ConnectMessage>().Any(m => m.Error != null));
		AreEqual(1, s.Venue.Requests.Count);
	}

	/// <summary>Checks balances and verifies that repeated polls report each fill only once.</summary>
	[TestMethod]
	public async Task PositionsAndFillsAreAccountScopedAndNotRepeated()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new PortfolioLookupMessage { TransactionId = 10, IsSubscribe = true }, CancellationToken);
		AreEqual("001", s.Output.OfType<PortfolioMessage>().Single().PortfolioName);
		var asset = s.Output.OfType<PositionChangeMessage>().Single(p => p.SecurityId == _btc);
		AreEqual(3.2m, asset.Changes[PositionChangeTypes.CurrentValue]);
		AreEqual(0.3m, asset.Changes[PositionChangeTypes.BlockedValue]);
		await s.Adapter.SendInMessageAsync(new OrderStatusMessage { TransactionId = 11, IsSubscribe = true }, CancellationToken);
		AreEqual(OrderStates.Active, s.Output.OfType<ExecutionMessage>().Single().OrderState);
		s.Venue.IsFilled = true;
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		await s.Adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		var orders = s.Output.OfType<ExecutionMessage>().Where(o => o.HasOrderInfo).ToArray();
		AreEqual(2, orders.Length);
		AreEqual(OrderStates.Done, orders[1].OrderState);
		AreEqual(0m, orders[1].Balance);
		var trade = s.Output.OfType<ExecutionMessage>().Single(o => o.TradePrice != null);
		AreEqual(995m, trade.TradePrice);
		AreEqual(0.1m, trade.TradeVolume);
		AreEqual(DateTimeKind.Utc, trade.ServerTime.Kind);
	}

	/// <summary>Verifies the v2 order payload and cancellation acknowledgement for the selected account.</summary>
	/// <param name="type">Order type to submit to the simulated exchange.</param>
	[TestMethod]
	[DataRow(OrderTypes.Market)]
	[DataRow(OrderTypes.Limit)]
	public async Task V2UsesExplicitAccountAndSignedAssetQuantity(OrderTypes type)
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var order = Buy();
		order.OrderType = type;
		if (type == OrderTypes.Market)
			order.Price = 0;
		await s.Adapter.SendInMessageAsync(order, CancellationToken);
		var request = s.Venue.Requests.Single(r => r.Method == HttpMethod.Post);
		AreEqual("/api/v2/crypto/trading/orders/?account_number=001", request.Path);
		AreEqual(_clientId, (string)request.Body["client_order_id"]);
		AreEqual("BTC-USD", (string)request.Body["symbol"]);
		AreEqual("buy", (string)request.Body["side"]);
		var config = request.Body[type == OrderTypes.Limit ? "limit_order_config" : "market_order_config"];
		AreEqual(0.1m, (decimal)config["asset_quantity"]);
		if (type == OrderTypes.Limit)
		{
			AreEqual(1000m, (decimal)config["limit_price"]);
			AreEqual("gtc", (string)config["time_in_force"]);
		}
		else
		{
			IsTrue(config["limit_price"] == null && config["time_in_force"] == null);
		}

		AreEqual(_orderId, s.Output.OfType<ExecutionMessage>().Single().OrderStringId);
		await s.Adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 4, OriginalTransactionId = 3, PortfolioName = "001", SecurityId = _btc,
		}, CancellationToken);
		AreEqual(OrderStates.Done, s.Output.OfType<ExecutionMessage>().Last().OrderState);
		AreEqual(4L, s.Output.OfType<ExecutionMessage>().Last().OriginalTransactionId);
	}

	/// <summary>Verifies that unsupported account or pair combinations cannot submit a buy order.</summary>
	/// <param name="status">Trading status of the simulated account.</param>
	/// <param name="tradable">Whether the account permits API trading.</param>
	/// <param name="portfolio">Requested account number.</param>
	/// <param name="symbol">Requested trading pair.</param>
	[TestMethod]
	[DataRow("active", false, "001", "BTC-USD")]
	[DataRow("active", true, "001", "ETH-USD")]
	[DataRow("active", true, "002", "BTC-USD")]
	[DataRow("active", true, "", "BTC-USD")]
	[DataRow("sell_only", true, "001", "BTC-USD")]
	[DataRow("deactivated", true, "001", "BTC-USD")]
	[CLSCompliant(false)]
	public async Task RequiresEligibleAccountAndPairBeforePosting(string status, bool tradable, string portfolio, string symbol)
	{
		using var s = new Session();
		s.Venue.Status = status;
		s.Venue.IsTradable = tradable;
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var order = Buy();
		order.PortfolioName = portfolio;
		order.SecurityId = new() { SecurityCode = symbol, BoardCode = _btc.BoardCode };
		await s.Adapter.SendInMessageAsync(order, CancellationToken);
		IsTrue(s.Output.OfType<ExecutionMessage>().Single().Error != null);
		IsFalse(s.Venue.Requests.Any(r => r.Method == HttpMethod.Post));
	}

	/// <summary>Ensures a denied order is submitted only once.</summary>
	[TestMethod]
	public async Task DeniedPostNeverFallsBackToAnotherEndpoint()
	{
		using var s = new Session();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		s.Venue.IsDenied = true;
		await s.Adapter.SendInMessageAsync(Buy(), CancellationToken);
		IsTrue(s.Output.OfType<ExecutionMessage>().Single().Error != null);
		AreEqual(1, s.Venue.Requests.Count(r => r.Method == HttpMethod.Post));
	}

	/// <summary>Checks credential persistence and rejection of a malformed seed before any request.</summary>
	[TestMethod]
	public async Task CredentialsRoundTripAndInvalidSeedFailsBeforeNetwork()
	{
		using var s = new Session();
		var settings = new SettingsStorage();
		await s.Adapter.SaveAsync(settings, CancellationToken);
		s.Adapter.Key = null;
		s.Adapter.Secret = null;
		await s.Adapter.LoadAsync(settings, CancellationToken);
		AreEqual("test", s.Adapter.Key.UnSecure());
		AreEqual(new byte[32].Base64(), s.Adapter.Secret.UnSecure());
		s.Adapter.Secret = "AQID".Secure();
		await s.Adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		AreEqual(0, s.Venue.Requests.Count);
		IsTrue(s.Output.OfType<ConnectMessage>().Any(m => m.Error != null));
	}
}
