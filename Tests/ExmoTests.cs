namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Exmo;
using StockSharp.Messages;

/// <summary>
/// EXMO public data and polling contract.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class ExmoTests : LiveMarketDataTestBase
{
	protected override MessageAdapter CreateAdapter() => new ExmoMessageAdapter(new IncrementalIdGenerator());

	protected override SecurityId TestSecurityId => new() { SecurityCode = "BTC/USDC", BoardCode = BoardCodes.Exmo };

	private ExmoMessageAdapter LocalAdapter(HistoryHttpServer server)
	{
		var adapter = new ExmoMessageAdapter(new IncrementalIdGenerator())
		{
			RestEndpoint = server.Address.AbsoluteUri,
			HeartbeatInterval = TimeSpan.Zero,
			BalanceCheckInterval = TimeSpan.FromMinutes(1),
		};
		adapter.RemoveTransactionalSupport();
		return adapter;
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task PrecisionIsIndependentOfMinimumPrice()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"BTC_USDC":{"min_price":"1","price_precision":2,"min_quantity":"0.001","max_quantity":"25"}}""", CancellationToken);
		await using var harness = new MarketDataTestHarness(LocalAdapter(server));
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var result = await harness.LookupSecuritiesAsync(new(), 5, TimeSpan.FromSeconds(3), CancellationToken);
		var symbol = result.Securities.Single();

		Assert.AreEqual(0.01m, symbol.PriceStep);
		Assert.AreEqual(0.001m, symbol.MinVolume);
		Assert.AreEqual(25m, symbol.MaxVolume);
		Assert.AreEqual("/v1.1/pair_settings", server.RequestTarget);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task MarketDataOnlyPublishesSubscribedTickersWithoutBalanceRequests()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"BTC_USDC":{"last_trade":"72.3","updated":1700000000},"ETH_USDC":{"last_trade":"10","updated":1700000000}}""", CancellationToken);
		var adapter = LocalAdapter(server);
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var ticks = new List<Level1ChangeMessage>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is Level1ChangeMessage tick)
				ticks.Add(tick);
			return default;
		};
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 12, SecurityId = TestSecurityId, IsSubscribe = true, DataType2 = DataType.Level1,
		}, CancellationToken);
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);

		Assert.AreEqual(0, harness.Errors.Length);
		Assert.AreEqual(1, ticks.Count);
		Assert.AreEqual(TestSecurityId, ticks[0].SecurityId);
		Assert.AreEqual(72.3m, ticks[0].Changes[Level1Fields.LastTradePrice]);
		Assert.AreEqual("/v1.1/ticker", server.RequestTarget);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task OverlappingTradePagesDeliverEachIdOnceInOrder()
	{
		var page = 0;
		await using var server = new HistoryHttpServer(() => ++page == 1
			? """{"BTC_USDC":[{"trade_id":12,"date":1700000001,"type":"sell","price":"9","quantity":"1"},{"trade_id":11,"date":1700000000,"type":"buy","price":"9","quantity":"2"}]}"""
			: """{"BTC_USDC":[{"trade_id":13,"date":1700000001,"type":"sell","price":"9","quantity":"1"},{"trade_id":12,"date":1700000001,"type":"sell","price":"9","quantity":"1"}]}""", CancellationToken);
		var adapter = LocalAdapter(server);
		adapter.BalanceCheckInterval = TimeSpan.Zero;
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var ids = new List<long>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is ExecutionMessage trade)
				ids.Add(trade.TradeId ?? -1);
			return default;
		};
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 13, SecurityId = TestSecurityId, IsSubscribe = true, DataType2 = DataType.Ticks,
		}, CancellationToken);
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		CollectionAssert.AreEqual(new long[] { 11, 12, 13 }, ids);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RemovingOneSubscriberKeepsTheOtherOnTheSamePair()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"BTC_USDC":{"last_trade":"72.3","updated":1700000000}}""", CancellationToken);
		var adapter = LocalAdapter(server);
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var ids = new List<long>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is Level1ChangeMessage tick)
				ids.Add(tick.OriginalTransactionId);
			return default;
		};

		foreach (var id in new long[] { 70, 71 })
		{
			await adapter.SendInMessageAsync(new MarketDataMessage
			{
				TransactionId = id, SecurityId = TestSecurityId, IsSubscribe = true, DataType2 = DataType.Level1,
			}, CancellationToken);
		}

		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 72, OriginalTransactionId = 70, SecurityId = TestSecurityId, IsSubscribe = false, DataType2 = DataType.Level1,
		}, CancellationToken);
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		CollectionAssert.AreEqual(new long[] { 71 }, ids);
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RepeatedBookAndTradeSubscriptionsHaveIndependentLifetime(bool book)
	{
		var page = 0;
		await using var server = new HistoryHttpServer(() => book
			? """{"BTC_USDC":{"bid":[["10","1","10"]],"ask":[["11","1","11"]]}}"""
			: $$$"""{"BTC_USDC":[{"trade_id":{{{++page}}},"date":1700000000,"type":"sell","price":"10","quantity":"1"}]}""", CancellationToken);
		var adapter = LocalAdapter(server);
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var ids = new List<long>();
		var type = book ? DataType.MarketDepth : DataType.Ticks;
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is QuoteChangeMessage depth)
				ids.Add(depth.OriginalTransactionId);
			if (message is ExecutionMessage trade)
				ids.Add(trade.OriginalTransactionId);
			return default;
		};

		foreach (var id in new long[] { 70, 71 })
		{
			await adapter.SendInMessageAsync(new MarketDataMessage
			{
				TransactionId = id, SecurityId = TestSecurityId, IsSubscribe = true, DataType2 = type,
			}, CancellationToken);
		}

		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 72, OriginalTransactionId = 70, SecurityId = TestSecurityId, IsSubscribe = false, DataType2 = type,
		}, CancellationToken);
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		CollectionAssert.AreEqual(new long[] { 70, 71, 71 }, ids);
	}
}
