namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.CoinCap;
using StockSharp.CoinCap.Native;
using StockSharp.Messages;

/// <summary>
/// CoinCap configuration and connection lifecycle without external credentials.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class CoinCapTests : HistoryTestBase
{
	[TestMethod]
	public async Task OnlyLegacySocketAddressIsMigrated()
	{
		using var adapter = new CoinCapMessageAdapter(new IncrementalIdGenerator());
		Assert.AreEqual("wss://wss.coincap.io", adapter.WebSocketEndpoint);
		var settings = new SettingsStorage();
		await adapter.SaveAsync(settings, CancellationToken);
		settings.SetValue(nameof(adapter.WebSocketEndpoint), "wss://ws.coincap.io/");
		await adapter.LoadAsync(settings, CancellationToken);
		Assert.AreEqual("wss://wss.coincap.io", adapter.WebSocketEndpoint);
		settings.SetValue(nameof(adapter.WebSocketEndpoint), "wss://market.example.test/stream");
		await adapter.LoadAsync(settings, CancellationToken);
		Assert.AreEqual("wss://market.example.test/stream", adapter.WebSocketEndpoint);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ConnectingAndDisconnectingAcknowledgeLocalSession()
	{
		await using var harness = new MarketDataTestHarness(new CoinCapMessageAdapter(new IncrementalIdGenerator())
		{
			Token = "dummy".Secure(),
		});
		await harness.ConnectAsync(TimeSpan.FromSeconds(2), CancellationToken);
		await harness.DisconnectAsync(TimeSpan.FromSeconds(2), CancellationToken);
	}

	[TestMethod]
	public async Task SupportsOnlyPublishedCoinCapFeeds()
	{
		using var adapter = new CoinCapMessageAdapter(new IncrementalIdGenerator());
		var types = new System.Collections.Generic.List<DataType>();
		await foreach (var type in adapter.GetSupportedMarketDataTypesAsync(default, null, null).WithCancellation(CancellationToken))
			types.Add(type);

		Assert.IsFalse(types.Contains(DataType.Ticks));
		Assert.IsTrue(types.Contains(DataType.Level1));
		CollectionAssert.AreEquivalent(new[] { 1, 5, 15, 30, 60, 120, 360, 720, 1440 },
			CoinCapMessageAdapter.AllTimeFrames.Select(t => (int)t.TotalMinutes).ToArray());
	}

	[TestMethod]
	public void SocketEscapesCredentialsAndRejectsInsecureEndpoints()
	{
		using var token = "test+key&x=1".Secure();
		var address = PricesPusherClient.BuildAddress("wss://prices.example.test/base/", ["bitcoin", "usdc"], token);
		Assert.AreEqual("wss://prices.example.test/base/prices?assets=bitcoin,usdc&apiKey=test%2Bkey%26x%3D1", address);
		Assert.Throws<ArgumentException>(() => PricesPusherClient.BuildAddress("ws://prices.example.test", ["bitcoin"], token));
		Assert.Throws<ArgumentException>(() => PricesPusherClient.BuildAddress("wss://prices.example.test/?a=b", ["bitcoin"], token));
	}

	[TestMethod]
	public void CandlesUseAssetSlugAndMillisecondBounds()
	{
		using var token = "dummy".Secure();
		using var client = new CoinCap.Native.HttpClient("rest.coincap.io", token);
		var start = DateTime.UnixEpoch.AddDays(1);
		var url = client.CreateCandlesUrl("bitcoin", "h6", start, start.AddHours(6));
		Assert.AreEqual("https://rest.coincap.io/v3/ta/bitcoin/candlesticks", url.GetLeftPart(UriPartial.Path));
		StringAssert.Contains(url.Query, "interval=h6");
		StringAssert.Contains(url.Query, "start=86400000");
		StringAssert.Contains(url.Query, "end=108000000");
		Assert.IsFalse(client.CreateCandlesUrl("bitcoin", "h6", null, null).Query.Contains("start="));
	}

	[TestMethod]
	public void PriceErrorsCannotBeParsedAsQuotesOrExposeSecrets()
	{
		var prices = PricesPusherClient.ParsePrices("""{"bitcoin":"51234.75","usdc":1}""");
		Assert.AreEqual(51234.75m, prices["bitcoin"]);
		var error = Assert.Throws<InvalidOperationException>(() =>
			PricesPusherClient.ParsePrices("""{"error":"Unauthorized: API key is required. dummy"}"""));
		Assert.IsFalse(error.Message.Contains("dummy"));
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LookupAndHistoryUseTheSameRankedUsdAsset()
	{
		var response = """{"data":[{"id":"bitcoin","symbol":"BTC","name":"Bitcoin"},{"id":"other","symbol":"BTC"},{"slug":"ethereum","symbol":"ETH"}]}""";
		await using var server = new HistoryHttpServer(() => response, CancellationToken);
		var adapter = new CoinCapMessageAdapter(new IncrementalIdGenerator()) { Token = "dummy".Secure() };
		await using var harness = new MarketDataTestHarness(adapter);
		var timeout = TimeSpan.FromSeconds(3);
		await harness.ConnectAsync(timeout, CancellationToken);

		const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
		var client = typeof(CoinCapMessageAdapter).GetField("_httpClient", flags).GetValue(adapter);
		client.GetType().GetField("_baseUrl", flags).SetValue(client, server.Address.AbsoluteUri.TrimEnd('/'));
		var result = await harness.LookupSecuritiesAsync(new(), 10, timeout, CancellationToken);
		Assert.AreEqual(2, result.Securities.Length);
		var btc = result.Securities.Single(s => s.SecurityId.SecurityCode == "BTC/USD");
		Assert.AreEqual(BoardCodes.CoinCap, btc.SecurityId.BoardCode);
		Assert.AreEqual("Bearer dummy", server.RequestHeaders["Authorization"]);
		StringAssert.StartsWith(server.RequestTarget, "/v3/assets?");

		response = """{"data":[{"timestamp":1700000000000,"open":"100.01","high":"102","low":"99.2","close":"101.99","volume":12}]}""";
		var candles = await harness.SubscribeAsync<TimeFrameCandleMessage>(
			TimeSpan.FromMinutes(1).TimeFrame(), btc.SecurityId, null, _ => true, timeout, CancellationToken);
		Assert.IsNull(candles.Error);
		Assert.IsNotNull(candles.Data);
		Assert.AreEqual(101.99m, candles.Data.ClosePrice);
		Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000).UtcDateTime, candles.Data.OpenTime);
		StringAssert.StartsWith(server.RequestTarget, "/v3/ta/bitcoin/candlesticks?");
	}
}
