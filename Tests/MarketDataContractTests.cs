namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using BithumbCandle = StockSharp.Bithumb.Native.Model.Ohlc;
using OrderBook = StockSharp.Bithumb.Native.Model.OrderBook;
using StockSharp.Deribit.Native.Model;
using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class MarketDataContractTests : HistoryTestBase
{
	[TestMethod]
	public async Task BitstampOffersTickerSnapshots()
	{
		using var adapter = new BitStamp.BitStampMessageAdapter(new IncrementalIdGenerator());
		var types = await adapter.GetSupportedMarketDataTypesAsync(default, null, null).ToArrayAsync(CancellationToken);
		IsTrue(types.Contains(DataType.Level1));
	}

	[TestMethod]
	public async Task BithumbOffersPublishedCandleIntervals()
	{
		using var adapter = new Bithumb.BithumbMessageAdapter(new IncrementalIdGenerator());
		var types = await adapter.GetSupportedMarketDataTypesAsync(default, null, null).ToArrayAsync(CancellationToken);
		foreach (var minutes in new[] { 1, 3, 5, 10, 15, 30, 60, 240, 1440 })
			IsTrue(types.Contains(TimeSpan.FromMinutes(minutes).TimeFrame()), minutes.ToString());
		IsFalse(types.Contains(TimeSpan.FromMinutes(2).TimeFrame()));
	}

	[TestMethod]
	[DataRow(1797264339628022L, 17972643396280220L)]
	[DataRow(1797264339628L, 17972643396280000L)]
	public void BithumbBookKeepsSourcePrecision(long timestamp, long ticks)
	{
		var book = JsonConvert.DeserializeObject<OrderBook>($$"""{"timestamp":{{timestamp}}}""");
		AreEqual(DateTime.UnixEpoch.AddTicks(ticks), book.Timestamp);
		AreEqual(DateTimeKind.Utc, book.Timestamp.Kind);
	}

	[TestMethod]
	public async Task BithumbUsesExclusiveKoreanTimeAndReturnsUtcCandlesInOrder()
	{
		var end = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
		var page = 0;
		Task<BithumbCandle[]> Load(DateTime before, int count)
		{
			++page;
			if (page == 1)
			{
				AreEqual("2026-12-10T09:00:01", Bithumb.Native.HttpClient.CandleTime(before));
				AreEqual(200, count);
				return Task.FromResult(Enumerable.Range(0, 200).Select(i => new BithumbCandle { Time = end.AddMinutes(-i) }).ToArray());
			}

			AreEqual(2, page);
			AreEqual("2026-12-10T05:41:00", Bithumb.Native.HttpClient.CandleTime(before));
			AreEqual(2, count);
			return Task.FromResult<BithumbCandle[]>([new() { Time = end.AddMinutes(-200) }, new() { Time = end.AddMinutes(-201) }]);
		}

		var candles = await Bithumb.BithumbMessageAdapter.LoadCandlesAsync(end.AddMinutes(-200), end, 202, Load, CancellationToken);
		AreEqual(201, candles.Count);
		for (var i = 0; i < candles.Count; i++)
			AreEqual(end.AddMinutes(i - 200), candles[i].Time);
	}

	[TestMethod]
	public void BithumbCandleUsesUtcOpenAndBaseVolume()
	{
		var candle = JsonConvert.DeserializeObject<BithumbCandle>("""
			{"market":"KRW-BTC","candle_date_time_utc":"2026-12-09T23:59:00","candle_date_time_kst":"2026-12-10T08:59:00",
			 "opening_price":68094000,"high_price":68112000,"low_price":68028000,"trade_price":68031000,
			 "timestamp":1796860795494,"candle_acc_trade_price":14062834.03475,"candle_acc_trade_volume":0.20659854,"unit":1}
			""", new JsonSerializerSettings { DateParseHandling = DateParseHandling.DateTimeOffset });
		var end = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
		var sub = new MarketDataMessage { TransactionId = 57, DataType2 = TimeSpan.FromMinutes(1).TimeFrame() };
		var msg = candle.ToCandleMessage(sub, end);
		AreEqual(end.AddMinutes(-1), msg.OpenTime);
		AreEqual(DateTimeKind.Utc, msg.OpenTime.Kind);
		AreEqual(57L, msg.OriginalTransactionId);
		AreEqual(68031000m, msg.ClosePrice);
		AreEqual(0.20659854m, msg.TotalVolume);
		AreEqual(CandleStates.Finished, msg.State);
		AreEqual(CandleStates.Active, candle.ToCandleMessage(sub, end.AddSeconds(-1)).State);
	}

	[TestMethod]
	public void DeribitTradeSequenceIsIndependentOfTimestamp()
	{
		var trades = JsonConvert.DeserializeObject<Trade[]>("""
			[
				{"trade_seq":101,"trade_id":"A","timestamp":1797256800000},
				{"trade_seq":102,"trade_id":"B","timestamp":1797256800000}
			]
			""");
		AreEqual(trades[0].TimeStamp, trades[1].TimeStamp);
		AreEqual(101L, trades[0].TradeSeq);
		AreEqual(102L, trades[1].TradeSeq);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CoinigyLookupFollowsMarketPages()
	{
		var page = 0;
		await using var server = new HistoryHttpServer(() =>
		{
			var number = ++page;
			return $$"""{"success":true,"currentPage":{{number}},"totalPages":2,"result":[{"marketId":{{number}}}]}""";
		}, CancellationToken);
		using var client = new Coinigy.Native.HttpClient(server.Address.AbsoluteUri, null, null);
		var symbols = await client.GetSymbolsAsync(CancellationToken).ToArrayAsync(CancellationToken);
		AreEqual(2, symbols.Length);
		AreEqual(1, symbols[0].MarketId);
		AreEqual(2, symbols[1].MarketId);
		IsTrue(server.RequestTarget.Contains("pageNumber=2", StringComparison.Ordinal));
		AreEqual(2, page);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task DeribitHistoryResumesWithinTheSameMillisecond()
	{
		var page = 0;
		await using var server = new HistoryHttpServer(() => ++page == 1
			? """{"result":{"trades":[{"trade_seq":101,"trade_id":"A","timestamp":1797256800000}],"has_more":true}}"""
			: """{"result":{"trades":[{"trade_seq":102,"trade_id":"B","timestamp":1797256800000},{"trade_seq":103,"trade_id":"C","timestamp":1797256800000}],"has_more":false}}""",
			CancellationToken);
		using var client = new Deribit.Native.HttpClient(server.Address);
		var time = DateTimeOffset.FromUnixTimeMilliseconds(1797256800000).UtcDateTime;
		var trades = await client.GetTrades("BTC-PERPETUAL", time, time, 2, TimeSpan.Zero, CancellationToken).ToArrayAsync(CancellationToken);
		AreEqual(2, trades.Length);
		AreEqual("A", trades[0].Id);
		AreEqual("B", trades[1].Id);
		IsTrue(server.RequestTarget.Contains("start_seq=102", StringComparison.Ordinal));
		IsFalse(server.RequestTarget.Contains("start_timestamp", StringComparison.Ordinal));
		AreEqual(2, page);
	}

	[TestMethod]
	public void BithumbSessionLimitIncludesEveryChannel()
	{
		var tickerSymbols = Enumerable.Range(1, 200).Select(i => "KRW-" + i).ToArray();
		var sessions = Bithumb.Native.PusherClient.Partition(tickerSymbols, tickerSymbols, tickerSymbols.Take(101)).ToArray();
		AreEqual(3, sessions.Length);
		AreEqual(250, sessions[0].Length);
		AreEqual(250, sessions[1].Length);
		AreEqual(1, sessions[2].Length);
		AreEqual(501, sessions.SelectMany(s => s).Distinct().Count());
		AreEqual(0, Bithumb.Native.PusherClient.Partition([], [], []).Count());
	}
}
