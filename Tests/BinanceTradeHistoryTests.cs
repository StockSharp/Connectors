namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Binance.Native;

/// <summary>Exercise the REST path used to fill the gap when the tick stream reconnects.</summary>
[TestClass]
public class BinanceTradeHistoryTests : BaseTestClass
{
	[TestMethod]
	[DataRow(BinanceSections.Spot, "/api/v3/", false)]
	[DataRow(BinanceSections.Spot, "/api/v3/", true)]
	[DataRow(BinanceSections.Futures, "/fapi/v1/", true)]
	[DataRow(BinanceSections.FuturesCoin, "/dapi/v1/", true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task TradeHistorySendsKeyOnlyForProtectedEndpoints(BinanceSections section, string prefix, bool hasKey)
	{
		await using var server = new HistoryHttpServer(() => "[]", CancellationToken);
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => new Uri(server.Address, uri.AbsolutePath));
		using var client = new HttpClient(hasKey ? "test-key".Secure() : null, null, false) { Parent = adapter };

		await client.GetHistoricalTrades(section, "BTCUSDT", 7068527917, 2, CancellationToken);

		IsTrue(server.RequestTarget.StartsWith(prefix + "historicalTrades?", StringComparison.Ordinal));
		IsTrue(server.RequestTarget.Contains("fromId=7068527917"));
		IsTrue(server.RequestTarget.Contains("limit=2"));
		server.RequestHeaders.TryGetValue("X-MBX-APIKEY", out var key);
		AreEqual(section == BinanceSections.Spot ? null : "test-key", key);
	}

	[TestMethod]
	[DataRow(BinanceSections.Futures)]
	[DataRow(BinanceSections.FuturesCoin)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task FuturesHistoryRequiresKeyBeforeSendingRequest(BinanceSections section)
	{
		await using var server = new HistoryHttpServer(() => "[]", CancellationToken);
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), _ => server.Address);
		using var client = new HttpClient(null, null, false) { Parent = adapter };

		await ThrowsAsync<InvalidOperationException>(() => client.GetHistoricalTrades(section, "BTCUSDT", 42, 2, CancellationToken));
		AreEqual(0, server.RequestTimes.Count);
	}
}
