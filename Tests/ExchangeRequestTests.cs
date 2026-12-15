namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class ExchangeRequestTests : HistoryTestBase
{
	[TestMethod]
	public void MarketTakeProfitHasAValidBinanceFuturesType()
	{
		var type = Binance.Native.Extensions.ToNative(OrderTypes.Conditional, BinanceSections.Futures, 0,
			new BinanceOrderCondition { Type = BinanceOrderConditionTypes.TakeProfit }, null, out var timeInForce);
		AreEqual("TAKE_PROFIT_MARKET", type);
		IsFalse(timeInForce);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task MassiveDividendsKeepUnadjustedCashAndFilterByPaymentDate()
	{
		Uri requestUri = null;
		using var http = new HttpClient(new HistoryHttpHandler(request =>
		{
			requestUri = request.RequestUri;
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("""
					{"results":[
						{"pay_date":"2026-03-01","cash_amount":0.55,"split_adjusted_cash_amount":0.11},
						{"pay_date":"2025-12-01","cash_amount":1.5},
						{"pay_date":"2026-01-05","cash_amount":1.25,"split_adjusted_cash_amount":0.25}
					],"status":"OK"}
					""", Encoding.UTF8, "application/json"),
			};
		}));
		var client = new PolygonIO.Native.RestClient(http, "massive.com");
		var results = await client.GetDividends(TimeSpan.Zero, "AAPL", new DateTime(2026, 1, 1), "asc", 100, "test", CancellationToken).ToArrayAsync(CancellationToken);
		AreEqual("/stocks/v1/dividends", requestUri.AbsolutePath);
		IsFalse(requestUri.Query.Contains("pay_date.gte", StringComparison.Ordinal));
		AreEqual(2, results.Length);
		AreEqual("2026-01-05", results[0].PayDate);
		AreEqual(1.25, results[0].CashAmount);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task OkxDemoDirectoryUsesTheSimulatedEnvironment()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"code":"0","data":[{"instType":"SPOT","instId":"BTC-USDT","instIdCode":10459}]}""", CancellationToken);
		using var auth = new Okex.Native.Authenticator(null, null, null, true);
		using var client = new Okex.Native.HttpClient(server.Address.AbsoluteUri.TrimEnd('/'), auth);
		var instruments = await client.GetInstrumentsAsync("SPOT", false, null, CancellationToken);
		AreEqual("BTC-USDT", instruments.Single().Id);
		IsTrue(server.RequestHeaders.TryGetValue("x-simulated-trading", out var value));
		AreEqual("1", value);
	}

	[TestMethod]
	public void TastyOrdersUseLiveOrAnExplicitSearchStart()
	{
		AreEqual("accounts/ACC1/orders/live", TastyTrade.Native.TastyTradeClient.OrderSearchPath("ACC1", null));
		var start = new DateTime(2026, 12, 9, 15, 30, 0, DateTimeKind.Utc);
		var path = TastyTrade.Native.TastyTradeClient.OrderSearchPath("ACC1", start);
		AreEqual("accounts/ACC1/orders?start-at=2026-12-09T15:30:00.0000000Z", Uri.UnescapeDataString(path));
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task OkxResolvesAndReusesNumericOrderCode()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"code":"0","data":[{"instType":"SWAP","instId":"BTC-USDT-SWAP","instIdCode":10459}]}""", CancellationToken);
		using var auth = new Okex.Native.Authenticator(null, null, null, false);
		using var client = new Okex.Native.HttpClient(server.Address.AbsoluteUri.TrimEnd('/'), auth);
		var code = await client.GetInstrumentCodeAsync("BTC-USDT-SWAP", CancellationToken);
		AreEqual(10459L, code);
		IsTrue(server.RequestTarget.Contains("instType=SWAP", StringComparison.Ordinal));
		AreEqual(code, await client.GetInstrumentCodeAsync("BTC-USDT-SWAP", CancellationToken));
		AreEqual(1, server.RequestTimes.Count);
		var arg = Newtonsoft.Json.Linq.JObject.FromObject(Okex.Native.PrivatePusherClient.CreateOrderArgument(code, "order-A"));
		AreEqual(10459L, (long)arg["instIdCode"]);
		IsNull(arg["instId"]);
		AreEqual("order-A", (string)arg["clOrdId"]);
	}

	[TestMethod]
	[DataRow("trade", "public/")]
	[DataRow("depth@100ms", "public/")]
	[DataRow("bookTicker", "public/")]
	[DataRow("kline_1m", "market/")]
	[DataRow("ticker", "market/")]
	[DataRow("forceOrder", "market/")]
	public void BinanceFuturesRoutesEachStream(string stream, string prefix)
	{
		var symbolStream = $"btcusdt@{stream}";
		AreEqual($"{prefix}stream?streams={symbolStream}", Binance.Native.PusherClient.GetStreamPath(BinanceSections.Futures, stream, [symbolStream]));
		AreEqual($"stream?streams={symbolStream}", Binance.Native.PusherClient.GetStreamPath(BinanceSections.Spot, stream, [symbolStream]));
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task FuturesTakeProfitUsesTheAlgoService()
	{
		await using var server = new HistoryHttpServer(() => """{"algoId":42,"clientAlgoId":"test","algoStatus":"NEW","orderType":"TAKE_PROFIT_MARKET","triggerPrice":"200"}""", CancellationToken);
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => new Uri(server.Address, uri.PathAndQuery));
		using var client = new Binance.Native.HttpClient("key".Secure(), "secret".Secure(), false) { Parent = adapter };
		var order = await client.RegisterOrder(BinanceSections.Futures, "BTCUSDT", "SELL", "TAKE_PROFIT_MARKET", null, null, 2, "test",
			200, null, true, null, null, null, false, CancellationToken);
		AreEqual("/fapi/v1/algoOrder", server.RequestTarget.Split('?')[0]);
		var data = server.RequestBody + server.RequestTarget;
		IsTrue(data.Contains("triggerPrice=200", StringComparison.Ordinal));
		IsTrue(data.Contains("algoType=CONDITIONAL", StringComparison.Ordinal));
		IsTrue(data.Contains("clientAlgoId=test", StringComparison.Ordinal));
		IsFalse(data.Contains("stopPrice=", StringComparison.Ordinal));
		AreEqual(42L, order.Id);
		AreEqual("test", order.ClientId);
		AreEqual("NEW", order.Status);
	}

	[TestMethod]
	public void BinanceAlgoEventUsesTheParentOrderId()
	{
		var report = Binance.Native.Model.ExecutionReport.FromAlgoUpdate(Newtonsoft.Json.Linq.JObject.Parse("""
			{"e":"ALGO_UPDATE","T":1750515742297,"E":1750515742303,
			 "o":{"caid":"test","aid":42,"at":"CONDITIONAL","o":"TAKE_PROFIT","s":"BTCUSDT","S":"SELL",
			 "f":"GTC","q":"2","X":"TRIGGERED","ai":"75","ap":"0","aq":"0","tp":"200","p":"199"}}
			"""));
		AreEqual(42L, report.OrderId);
		AreEqual("test", report.ClientId);
		AreEqual(200d, report.FutStopPrice);
		AreEqual(OrderStates.Active, Binance.Native.Extensions.ToOrderState(report.OrderStatus));
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task BinanceConditionalCancelUsesOnlyTheAlgoId()
	{
		await using var server = new HistoryHttpServer(() => """{"code":200,"msg":"success"}""", CancellationToken);
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => new Uri(server.Address, uri.PathAndQuery));
		using var client = new Binance.Native.HttpClient("key".Secure(), "secret".Secure(), false) { Parent = adapter };
		await client.CancelOrder(BinanceSections.Futures, "BTCUSDT", 42, "a", "b", false, CancellationToken, true);
		AreEqual("/fapi/v1/algoOrder", server.RequestTarget.Split('?')[0]);
		var data = server.RequestBody + server.RequestTarget;
		IsTrue(data.Contains("algoId=42", StringComparison.Ordinal));
		IsFalse(data.Contains("orderId=", StringComparison.Ordinal));
		IsFalse(data.Contains("clientAlgoId=", StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CoinhakoDoesNotRepeatFailedTlsNegotiation()
	{
		using var client = new Coinhako.Native.CoinhakoRestClient("https://example.test", null, null);
		var attempts = 0;
		using var http = new HttpClient(new HistoryHttpHandler(req =>
		{
			attempts++;
			throw new HttpRequestException("TLS", new System.Security.Authentication.AuthenticationException());
		}));
		HistoryHttpHandler.ReplaceClient(client, http, "_http");
		var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(async () =>
			await client.GetSpotsAsync(null, "SGD", CancellationToken));
		IsTrue(failure.InnerException is System.Security.Authentication.AuthenticationException);
		AreEqual(1, attempts);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CoinhakoProductionSpotPathAndFields()
	{
		using var adapter = new Coinhako.CoinhakoMessageAdapter(new IncrementalIdGenerator());
		using var client = new Coinhako.Native.CoinhakoRestClient(adapter.RestEndpoint, null, null);
		using var http = new HttpClient(new HistoryHttpHandler(req =>
		{
			AreEqual("https://api.coinhako.com/v1/price/spots?base_currency=BTC&counter_currency=SGD", req.RequestUri.AbsoluteUri);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("""[{"buy_price":"60503.53","sell_price":"60316.18","symbol":"BTC-SGD"}]"""),
			};
		}));
		HistoryHttpHandler.ReplaceClient(client, http, "_http");
		var spot = (await client.GetSpotsAsync("BTC", "SGD", CancellationToken)).Single();
		AreEqual("BTC-SGD", spot.Symbol);
		AreEqual(60503.53m, spot.BuyPrice);
		AreEqual(60316.18m, spot.SellPrice);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CoinhakoSignsTheFullNewUri()
	{
		using var key = ECDsa.Create(ECCurve.CreateFromFriendlyName("secp256k1"));
		using var client = new Coinhako.Native.CoinhakoRestClient("https://api.coinhako.com", "abcd".Secure(), key.ExportPkcs8PrivateKeyPem().Secure());
		using var http = new HttpClient(new HistoryHttpHandler(req =>
		{
			const string uri = "https://api.coinhako.com/v1/accounts/balances?currency=SGD";
			AreEqual(uri, req.RequestUri.AbsoluteUri);
			var created = req.Headers.GetValues("X-API-Timestamp").Single();
			var signature = Convert.FromHexString(req.Headers.GetValues("X-API-Signature").Single());
			var digest = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()));
			var message = $"method=GET&target-uri={uri}&content-digest={digest}&created={created}&alg=ecdsa-secp256k1-sha256";
			IsTrue(key.VerifyData(message.UTF8(), signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
		}));
		HistoryHttpHandler.ReplaceClient(client, http, "_http");
		AreEqual(0, (await client.GetBalancesAsync("SGD", CancellationToken)).Length);
	}
}
