namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Binance.Native;
using StockSharp.Messages;

/// <summary>Exercise the REST path used to fill the gap when the tick stream reconnects.</summary>
[TestClass]
public class BinanceTradeHistoryTests : BaseTestClass
{
	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task TradeHistoryReportsTheAggressorOppositeTheMaker()
	{
		var timeout = TimeSpan.FromSeconds(5);
		string reply = null;
		await using var server = new HistoryHttpServer(() => reply, CancellationToken);
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			reply = uri.AbsolutePath switch
			{
				"/fapi/v1/time" => $$"""{"serverTime":{{(long)DateTime.UtcNow.ToUnix(false)}}}""",
				"/fapi/v1/aggTrades" => """[{"f":100}]""",
				"/fapi/v1/historicalTrades" => """
					[{"id":100,"time":1709296296504,"price":2.815,"qty":10.6,"isBuyerMaker":true},
					 {"id":200,"time":1709296310803,"price":2.7778,"qty":208.7,"isBuyerMaker":false}]
					""",
				_ => throw new InvalidOperationException(uri.AbsolutePath),
			};
			return new Uri(server.Address, uri.PathAndQuery);
		})
		{
			Key = "test-key".Secure(),
			Sections = [BinanceSections.Futures],
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(timeout, CancellationToken);
		var reader = harness.CreateReader();
		var from = new DateTime(2024, 3, 1, 12, 31, 0, DateTimeKind.Utc);
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = adapter.TransactionIdGenerator.GetNextId(),
			SecurityId = $"TONUSDT@{BoardCodes.BinanceFut}".ToSecurityId(),
			DataType2 = DataType.Ticks, IsSubscribe = true, From = from, To = from.AddMinutes(1), Count = 2,
		}, CancellationToken);

		var first = await reader.WaitAsync<ExecutionMessage>(m => m.TradeId == 100, timeout, CancellationToken);
		var second = await reader.WaitAsync<ExecutionMessage>(m => m.TradeId == 200, timeout, CancellationToken);
		AreEqual(Sides.Sell, first.OriginSide);
		AreEqual(Sides.Buy, second.OriginSide);
	}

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
