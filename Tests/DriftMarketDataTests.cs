namespace StockSharp.Connectors.Tests;

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.IO;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.Algo.Storages;
using StockSharp.Drift;
using StockSharp.Drift.Native;
using StockSharp.Drift.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Replays Drift records through the original conversions and StockSharp storage after Velocity closed.
/// </summary>
[TestClass]
public class DriftMarketDataTests : HistoryTestBase
{
	[TestMethod]
	[DataRow("gzip")]
	[DataRow("br")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task CompressedTradeHistoryIsDecoded(string encoding)
	{
		using var body = new MemoryStream();
		using (Stream compressor = encoding == "gzip"
			? new GZipStream(body, CompressionMode.Compress, true)
			: new BrotliStream(body, CompressionMode.Compress, true))
			await compressor.WriteAsync("""{"success":true,"records":[{"ts":42}]}"""u8.ToArray(), CancellationToken);
		await using var server = new HistoryHttpServer(() =>
		{
			var content = new ByteArrayContent(body.ToArray());
			content.Headers.ContentEncoding.Add(encoding);
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
		}, CancellationToken);
		using var client = new DriftRestClient("https://data.example", "https://dlob.example");
		var dataClient = (HttpClient)typeof(DriftRestClient).GetField("_dataClient", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client);
		dataClient.BaseAddress = server.Address;
		var trades = await client.GetTradesAsync("SOL-PERP", 1, CancellationToken);

		AreEqual("/market/SOL-PERP/trades?limit=1", server.RequestTarget);
		AreEqual(1, trades.Length);
		AreEqual(42L, trades[0].Timestamp);
	}

	private static readonly SecurityId _securityId = new() { SecurityCode = "SOL-PERP", BoardCode = BoardCodes.Drift };

	// Recorded fields from Velocity's public SOL-PERP market, trade and one-minute candle responses.
	private static DriftMarket ReadMarket() => JsonConvert.DeserializeObject<DriftMarket>("""
		{
			"symbol":"SOL-PERP","marketIndex":0,"marketType":"perp","status":"settlement",
			"baseAsset":"SOL","quoteAsset":"USDT","precision":9,"price":"60.938610",
			"oraclePrice":"60.759868","markPrice":"60.745000","fundingRateUpdateTs":1798682462
		}
		""");

	/// <summary>Checks the original instrument identity and price scale.</summary>
	[TestMethod]
	public void Securities()
	{
		var security = DriftMessageAdapter.CreateSecurity(ReadMarket(), 42);
		AreEqual(_securityId, security.SecurityId);
		AreEqual(42L, security.OriginalTransactionId);
		AreEqual(SecurityTypes.Future, security.SecurityType);
		AreEqual("PERPETUAL", security.Class);
		AreEqual("SOL/USDT perpetual", security.Name);
		AreEqual(0.000001m, security.PriceStep);
	}

	/// <summary>Checks that the recorded market in settlement is no longer marked as trading.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task Level1()
	{
		var level1 = await ReadBackAsync(
			adapter => adapter.SendLevel1Async(ReadMarket(), 42, CancellationToken),
			registry => registry.GetLevel1MessageStorage(_securityId), 1798682462L.FromUnix());

		AreEqual(SecurityStates.Stoped, level1.Changes[Level1Fields.State]);
		AreEqual(60.93861m, level1.Changes[Level1Fields.LastTradePrice]);
		AreEqual(60.745m, level1.Changes[Level1Fields.SettlementPrice]);
		AreEqual(60.759868m, level1.Changes[Level1Fields.Index]);
	}

	/// <summary>Checks the SOL-PERP example published in Velocity's DLOB documentation.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task OrderBook()
	{
		// https://docs.velocity.exchange/developers/ecosystem-builders/orderbook-and-ws
		var book = JsonConvert.DeserializeObject<DriftDlobBook>("""
			{
				"marketName":"SOL-PERP","marketType":"perp","ts":1783268433645,
				"bids":[{"price":"81114210","size":"1000000000"},{"price":"80260400","size":"406202100000"}],
				"asks":[{"price":"81130450","size":"1000000000"},{"price":"86603580","size":"61635300000"}]
			}
			""");
		var depth = await ReadBackAsync(
			adapter => adapter.SendDepthAsync(book, ReadMarket(), 42, 2, CancellationToken),
			registry => registry.GetQuoteMessageStorage(_securityId), 1783268433645L.FromUnix(false),
			message => AreEqual(QuoteChangeStates.SnapshotComplete, message.State));

		AreEqual(2, depth.Bids.Length);
		AreEqual(2, depth.Asks.Length);
		AreEqual((81.11421m, 1m), (depth.Bids[0].Price, depth.Bids[0].Volume));
		AreEqual((80.2604m, 406.2021m), (depth.Bids[1].Price, depth.Bids[1].Volume));
		AreEqual((81.13045m, 1m), (depth.Asks[0].Price, depth.Asks[0].Volume));
		AreEqual((86.60358m, 61.6353m), (depth.Asks[1].Price, depth.Asks[1].Volume));
	}

	/// <summary>Checks the fill ID, direction, size and execution price in recorded trades.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task Ticks()
	{
		var trade = JsonConvert.DeserializeObject<DriftTrade>("""
			{
				"ts":1798683264,"symbol":"SOL-PERP","fillRecordId":"45796","takerOrderDirection":"short",
				"baseAssetAmountFilled":"17.870000000","quoteAssetAmountFilled":"1088.972960"
			}
			""");
		var tick = await ReadBackAsync(
			adapter => adapter.SendTradeAsync(trade, trade.Symbol, 42, CancellationToken),
			registry => registry.GetTickMessageStorage(_securityId), 1798683264L.FromUnix());

		AreEqual(DataType.Ticks, tick.DataType);
		AreEqual(45796L, tick.TradeId);
		AreEqual(Sides.Sell, tick.OriginSide);
		AreEqual(17.87m, tick.TradeVolume);
		AreEqual(1088.972960m / 17.87m, tick.TradePrice);
	}

	/// <summary>Checks the minute containing the recorded fill.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task Candles()
	{
		var candle = JsonConvert.DeserializeObject<DriftCandle>("""
			{
				"ts":1798683240,"fillOpen":60.9386,"fillHigh":60.93861,"fillLow":60.9386,
				"fillClose":60.93861,"baseVolume":25.36,"quoteVolume":1545.403145
			}
			""");
		var minute = TimeSpan.FromMinutes(1);
		var saved = await ReadBackAsync(
			adapter => adapter.SendCandleAsync(_securityId.SecurityCode, candle, minute, 42, CandleStates.Finished, CancellationToken),
			registry => registry.GetTimeFrameCandleMessageStorage(_securityId, minute), 1798683240L.FromUnix(),
			message =>
			{
				AreEqual(minute, ((TimeFrameCandleMessage)message).TypedArg);
				// The binary candle format stores OHLC and base volume. Only the adapter supplies turnover.
				AreEqual(1545.403145m, message.TotalPrice);
			});

		IsTrue(saved is TimeFrameCandleMessage);
		AreEqual(CandleStates.Finished, saved.State);
		AreEqual(minute, saved.CloseTime - saved.OpenTime);
		AreEqual(minute.TimeFrame(), saved.DataType);
		AreEqual(60.9386m, saved.OpenPrice);
		AreEqual(60.93861m, saved.HighPrice);
		AreEqual(60.9386m, saved.LowPrice);
		AreEqual(60.93861m, saved.ClosePrice);
		AreEqual(25.36m, saved.TotalVolume);
	}

	private async Task<T> ReadBackAsync<T>(Func<DriftMessageAdapter, ValueTask> send,
		Func<StorageRegistry, IMarketDataStorage<T>> getStorage, DateTime expectedTime, Action<T> checkEmitted = null)
		where T : Message, ISecurityIdMessage, IServerTimeMessage, IOriginalTransactionIdMessage
	{
		var adapter = new DriftMessageAdapter(new IncrementalIdGenerator());
		await using var harness = new MarketDataTestHarness(adapter);
		var reader = harness.CreateReader();
		await send(adapter);
		var emitted = await reader.WaitAsync<T>(null, TimeSpan.FromSeconds(3), CancellationToken);
		var last = ResetTimeOrder();
		Validate(emitted, _securityId, expectedTime, expectedTime, ref last);
		AreEqual(42L, emitted.OriginalTransactionId);
		checkEmitted?.Invoke(emitted);

		using var drive = new LocalMarketDataDrive(new MemoryFileSystem(), "drift-recordings");
		using var registry = new StorageRegistry { DefaultDrive = drive };
		var storage = getStorage(registry);
		AreEqual(1, await storage.SaveAsync([emitted], CancellationToken));
		var saved = (await storage.LoadAsync(expectedTime.Date).ToArrayAsync(CancellationToken)).Single();
		Validate(saved, _securityId, expectedTime, expectedTime, ref last);
		return saved;
	}
}
