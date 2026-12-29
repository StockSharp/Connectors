namespace StockSharp.Connectors.Tests;

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.BinanceHistory;
using StockSharp.Messages;

/// <summary>
/// Tests for the BinanceHistory connector.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class BinanceHistoryTests : HistoryTestBase
{
	[TestMethod]
	[DataRow(nameof(BinHistCandlesFut))]
	[DataRow(nameof(BinHistCandlesFutCoin))]
	[DataRow(nameof(BinHistCandlesSpot))]
	[Timeout(10000)]
	public void CandleIntervalsHaveSeparateCasesBelowTheHangCollectorLimit(string testName)
	{
		var method = typeof(BinanceHistoryTests).GetMethod(testName);
		var timeout = method.GetCustomAttribute<TimeoutAttribute>();
		IsTrue(timeout.CooperativeCancellation);
		IsLess(timeout.Timeout, 180000, "Each case must time out before the three-minute hang collector.");
		AreEqual(12, method.GetCustomAttributes<DataRowAttribute>().Count());
	}

	[TestMethod]
	[DataRow(BoardCodes.Binance, "spot")]
	[DataRow(BoardCodes.BinanceFut, "futures/um")]
	[DataRow(BoardCodes.BinanceCoin, "futures/cm")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ArchiveBodiesAreDownloadedAsynchronouslyBeforeUnzipping(string board, string section)
	{
		using var body = new AsyncArchiveStream(CreateArchive("1704067200000,100,102,99,101,10,1704067259999,0,12,4,0,0\n"));
		Uri requested = null;
		using var http = new HttpClient(new HistoryHttpHandler(request =>
		{
			requested = request.RequestUri;
			return new(HttpStatusCode.OK) { Content = new StreamContent(body) };
		})) { MaxResponseContentBufferSize = 16 };
		var adapter = CreateAdapter<BinanceHistoryMessageAdapter>(a => a.CheckDates = false);
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);
		var symbol = board == BoardCodes.BinanceCoin ? "BTCUSD_PERP" : "BTCUSDT";
		var from = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var candles = await DownloadCandles(adapter, new() { SecurityCode = symbol, BoardCode = board },
			TimeSpan.FromMinutes(1), from, from.EndOfDay(), count: 1).ToArrayAsync(CancellationToken);

		AreEqual($"/data/{section}/daily/klines/{symbol}/1m/{symbol}-1m-2024-01-01.zip", requested.AbsolutePath);
		AreEqual(1, candles.Length);
		AreEqual(from, candles[0].OpenTime);
		AreEqual(101m, candles[0].ClosePrice);
		AreEqual(12, candles[0].TotalTicks);
		IsTrue(body.IsDisposed);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ArchiveBodyReadHonorsTheHttpTimeout()
	{
		using var body = new AsyncArchiveStream(null);
		using var http = new HttpClient(new HistoryHttpHandler(_ => new(HttpStatusCode.OK)
		{
			Content = new StreamContent(body),
		})) { Timeout = TimeSpan.FromMilliseconds(250) };
		var adapter = CreateAdapter<BinanceHistoryMessageAdapter>(a => a.CheckDates = false);
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);
		var from = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

		await ThrowsAsync<OperationCanceledException>(async () =>
			await DownloadCandles(adapter, new() { SecurityCode = "BTCUSD_PERP", BoardCode = BoardCodes.BinanceCoin },
				TimeSpan.FromMinutes(1), from, from.EndOfDay(), count: 1)
				.ToArrayAsync(CancellationToken).AsTask().WaitAsync(CancellationToken));

		IsFalse(CancellationToken.IsCancellationRequested);
		IsTrue(body.IsReadStarted);
		IsTrue(body.IsReadCanceled);
		IsTrue(body.IsDisposed);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[RegionalLiveTests]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistLookupAll()
	{
		SkipUnlessLive();

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAdapter<BinanceHistoryMessageAdapter>(), LookupAll).WithCancellation(CancellationToken))
			counter++;
		IsGreater(counter, 3000);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistLookupLimit()
	{
		SkipUnlessLive();

		const int count = 300;

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAdapter<BinanceHistoryMessageAdapter>(), new() { Count = count }).WithCancellation(CancellationToken))
			counter++;
		AreEqual(count, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1, 0)]
	[DataRow(60, 1440)]
	[DataRow(180, 1440)]
	[DataRow(300, 864)]
	[DataRow(900, 288)]
	[DataRow(1800, 144)]
	[DataRow(3600, 72)]
	[DataRow(7200, 84)]
	[DataRow(14400, 42)]
	[DataRow(21600, 28)]
	[DataRow(43200, 14)]
	[DataRow(86400, 7)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task BinHistCandlesFut(int intervalSeconds, int expectedCount)
	{
		SkipUnlessLive();

		return DownloadCandlesMultiTf<BinanceHistoryMessageAdapter>($"BTCUSDT@{BoardCodes.BinanceFut}".ToSecurityId(), SecurityTypes.Future, new DateTime(2022, 11, 21).UtcKind(), new()
		{
			{ TimeSpan.FromSeconds(intervalSeconds), expectedCount },
		}, CancellationToken);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1, 0)]
	[DataRow(60, 1440)]
	[DataRow(180, 1440)]
	[DataRow(300, 864)]
	[DataRow(900, 288)]
	[DataRow(1800, 144)]
	[DataRow(3600, 72)]
	[DataRow(7200, 84)]
	[DataRow(14400, 42)]
	[DataRow(21600, 28)]
	[DataRow(43200, 14)]
	[DataRow(86400, 7)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task BinHistCandlesFutCoin(int intervalSeconds, int expectedCount)
	{
		SkipUnlessLive();

		return DownloadCandlesMultiTf<BinanceHistoryMessageAdapter>($"BTCUSD_PERP@{BoardCodes.BinanceCoin}".ToSecurityId(), SecurityTypes.Future, new DateTime(2022, 11, 21).UtcKind(), new()
		{
			{ TimeSpan.FromSeconds(intervalSeconds), expectedCount },
		}, CancellationToken);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1, 86400)]
	[DataRow(60, 1440)]
	[DataRow(180, 1440)]
	[DataRow(300, 864)]
	[DataRow(900, 288)]
	[DataRow(1800, 144)]
	[DataRow(3600, 72)]
	[DataRow(7200, 84)]
	[DataRow(14400, 42)]
	[DataRow(21600, 28)]
	[DataRow(43200, 14)]
	[DataRow(86400, 7)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task BinHistCandlesSpot(int intervalSeconds, int expectedCount)
	{
		SkipUnlessLive();

		return DownloadCandlesMultiTf<BinanceHistoryMessageAdapter>($"BTCUSDT@{BoardCodes.Binance}".ToSecurityId(), default, new DateTime(2022, 11, 21).UtcKind(), new()
		{
			{ TimeSpan.FromSeconds(intervalSeconds), expectedCount },
		}, CancellationToken);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistTicksFut()
	{
		SkipUnlessLive();

		var secId = $"BTCUSDT@{BoardCodes.BinanceFut}".ToSecurityId();
		var from = new DateTime(2022, 11, 21).UtcKind();
		var to = from.EndOfDay();

		const int maxCount = 10000;
		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadTicks(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, maxCount, SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(maxCount, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistTicksFutCoin()
	{
		SkipUnlessLive();

		var secId = $"BTCUSD_PERP@{BoardCodes.BinanceCoin}".ToSecurityId();
		var from = new DateTime(2022, 11, 21).UtcKind();
		var to = from.EndOfDay();

		const int maxCount = 10000;
		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadTicks(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, maxCount, SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(maxCount, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistTicksSpot()
	{
		SkipUnlessLive();

		var secId = $"BTCUSDT@{BoardCodes.Binance}".ToSecurityId();
		var from = new DateTime(2022, 11, 21).UtcKind();
		var to = from.EndOfDay();

		const int maxCount = 10000;
		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadTicks(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, maxCount).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(maxCount, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistLevel1Fut()
	{
		SkipUnlessLive();

		var secId = $"BTCUSDT@{BoardCodes.BinanceFut}".ToSecurityId();
		var from = new DateTime(2024, 02, 01).UtcKind();
		var to = from.EndOfDay();

		const int maxCount = 10000;
		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadLevel1(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, maxCount, secType: SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(maxCount, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistLevel1FutCoin()
	{
		SkipUnlessLive();

		var secId = $"BTCUSD_PERP@{BoardCodes.BinanceCoin}".ToSecurityId();
		var from = new DateTime(2024, 02, 01).UtcKind();
		var to = from.EndOfDay();

		const int maxCount = 10000;
		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadLevel1(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, maxCount, secType: SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(maxCount, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistOrderBookFut()
	{
		SkipUnlessLive();

		var secId = $"BTCUSDT@{BoardCodes.BinanceFut}".ToSecurityId();
		var from = new DateTime(2025, 04, 01).UtcKind();
		var to = from.EndOfDay();

		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadOrderBook(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, 2520, SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(2520, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[RegionalLiveTests]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task BinHistOrderBookFutCoin()
	{
		SkipUnlessLive();

		var secId = $"BTCUSD_PERP@{BoardCodes.BinanceCoin}".ToSecurityId();
		var from = new DateTime(2025, 04, 01).UtcKind();
		var to = from.EndOfDay();

		var lastTime = ResetTimeOrder();
		var counter = 0;
		await foreach (var msg in DownloadOrderBook(CreateAdapter<BinanceHistoryMessageAdapter>(), secId, from, to, 2520, SecurityTypes.Future).WithCancellation(CancellationToken))
		{
			Validate(msg, secId, from, to, ref lastTime);
			counter++;
		}
		AreEqual(2520, counter);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task SpotLookupUsesPublicMarketDataEndpoint()
	{
		using var http = new HttpClient(new HistoryHttpHandler(request =>
			request.RequestUri.Host == "data-api.binance.vision" &&
			request.RequestUri.AbsolutePath == "/api/v3/exchangeInfo"
				? new(HttpStatusCode.OK)
				{
					Content = new StringContent("""{"symbols":[{"symbol":"BTCUSDT","baseAsset":"BTC","quoteAssetPrecision":8}]}"""),
				}
				: new((HttpStatusCode)451)));
		var adapter = CreateAdapter<BinanceHistoryMessageAdapter>();
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);

		var securities = await DownloadSecurities(adapter, new()
		{
			SecurityType = SecurityTypes.CryptoCurrency,
			Count = 1,
		}).ToArrayAsync(CancellationToken);

		AreEqual(1, securities.Length);
		AreEqual("BTCUSDT", securities[0].SecurityId.SecurityCode);
		AreEqual(BoardCodes.Binance, securities[0].SecurityId.BoardCode);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LookupPropagatesHttpFailure()
	{
		var adapter = CreateAdapter<BinanceHistoryMessageAdapter>();
		using var http = new HttpClient(new HistoryHttpHandler(_ => new((HttpStatusCode)451)
		{
			Content = new StringContent("Unavailable from this location."),
		}));
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);

		await ThrowsAsync<HttpRequestException>(async () =>
		{
			await foreach (var _ in DownloadSecurities(adapter, LookupAll).WithCancellation(CancellationToken))
			{
			}
		});
	}

	[TestMethod]
	[DataRow(false, false)]
	[DataRow(true, false)]
	[DataRow(false, true)]
	[DataRow(true, true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task DepthBandsBecomeSeparatePriceBuckets(bool inverse, bool fractionalBands)
	{
		var csv = inverse
			? "timestamp,percentage,depth,notional\n2024-01-01 00:00:00,-2,30,12.95\n2024-01-01 00:00:00,-1,10,3.7\n2024-01-01 00:00:00,1,10,2.96\n2024-01-01 00:00:00,2,30,7.96\n"
			: "timestamp,percentage,depth,notional\n2024-01-01 00:00:00,-2,30,2600\n2024-01-01 00:00:00,-1,10,1000\n2024-01-01 00:00:00,1,10,1250\n2024-01-01 00:00:00,2,30,4210\n";
		if (fractionalBands)
			csv = csv.Replace(",-2,", ",-0.2,").Replace(",-1,", ",-0.1,").Replace(",1,", ",0.1,").Replace(",2,", ",0.2,");

		var books = await ReadDepth(inverse, csv);

		AreEqual(1, books.Length);
		AreEqual(100m, books[0].Bids[0].Price);
		AreEqual(80m, books[0].Bids[1].Price);
		AreEqual(125m, books[0].Asks[0].Price);
		AreEqual(148m, books[0].Asks[1].Price);
		AreEqual(10m, books[0].Bids[0].Volume);
		AreEqual(20m, books[0].Bids[1].Volume);
		IsTrue(books[0].Bids.All(q => q.StartPosition is null));
	}

	[TestMethod]
	[DataRow("-1,10,1000\n2024-01-01 00:00:00,-2,5,1500\n", "Invalid cumulative depth")]
	[DataRow("-1,10,1000\n2024-01-01 00:00:00,1,10,500\n", "Crossed depth bands")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task InvalidArchiveDepthIsRejected(string rows, string expectedError)
	{
		var csv = "timestamp,percentage,depth,notional\n2024-01-01 00:00:00," + rows;
		var error = await ThrowsAsync<InvalidDataException>(() => ReadDepth(false, csv));
		IsTrue(error.Message.Contains(expectedError));
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task TradeArchiveReportsTheAggressorOppositeTheMaker()
	{
		const string csv = "id,price,qty,quote_qty,time,is_buyer_maker\n"
			+ "100,2.815,10.6,29.839,1709296296504,true\n"
			+ "200,2.7778,208.7,579.72686,1709296310803,false\n";
		var zip = CreateArchive(csv);
		using var http = new HttpClient(new HistoryHttpHandler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
		using var adapter = CreateAdapter<BinanceHistoryMessageAdapter>(a => a.CheckDates = false);
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);
		var id = $"TONUSDT@{BoardCodes.BinanceFut}".ToSecurityId();
		var from = new DateTime(2024, 3, 1).UtcKind();
		var trades = await DownloadTicks(adapter, id, from, from.EndOfDay(), 2, SecurityTypes.Future).ToArrayAsync(CancellationToken);

		AreEqual(2, trades.Length);
		AreEqual(100L, trades[0].TradeId);
		AreEqual(Sides.Sell, trades[0].OriginSide);
		AreEqual(Sides.Buy, trades[1].OriginSide);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task MarchDepthUsesThePriceAndVolumeOfEachBand()
	{
		const string rows = "timestamp,percentage,depth,notional\n"
			+ "2024-03-01 00:00:09,-2,3978.172,240609140.50895\n"
			+ "2024-03-01 00:00:09,-1,1422.882,86655558.63244\n"
			+ "2024-03-01 00:00:09,1,994.440,61130300.82184\n"
			+ "2024-03-01 00:00:09,2,2489.701,154029151.52097\n";
		var book = (await ReadDepth(false, rows, new DateTime(2024, 3, 1).UtcKind())).Single();

		AreEqual(86655558.63244m / 1422.882m, book.Bids[0].Price);
		AreEqual(61130300.82184m / 994.440m, book.Asks[0].Price);
		AreEqual(2555.290m, book.Bids[1].Volume);
		AreEqual(1495.261m, book.Asks[1].Volume);
		IsTrue(book.Bids[0].Price < book.Asks[0].Price);
	}

	private async Task<QuoteChangeMessage[]> ReadDepth(bool inverse, string csv, DateTime? day = null)
	{
		var zip = CreateArchive(csv);

		using var http = new HttpClient(new HistoryHttpHandler(request => new(HttpStatusCode.OK)
		{
			Content = request.RequestUri.Host == "data.binance.vision"
				? new ByteArrayContent(zip)
				: new StringContent("{\"symbols\":[{\"symbol\":\"BTCUSD_PERP\",\"contractSize\":37}]}"),
		}));
		var adapter = CreateAdapter<BinanceHistoryMessageAdapter>(a => a.CheckDates = false);
		HistoryHttpHandler.ReplaceClient(adapter.FindAdapter<BinanceHistoryMessageAdapter>(), http);
		var secId = new SecurityId
		{
			SecurityCode = inverse ? "BTCUSD_PERP" : "BTCUSDT",
			BoardCode = inverse ? BoardCodes.BinanceCoin : BoardCodes.BinanceFut,
		};
		var from = day ?? new DateTime(2024, 1, 1).UtcKind();
		return await DownloadOrderBook(adapter, secId, from, from.AddHours(1), 1, SecurityTypes.Future)
			.ToArrayAsync(CancellationToken);
	}

	private static byte[] CreateArchive(string csv)
	{
		using var zip = new MemoryStream();
		using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
		{
			using var writer = new StreamWriter(archive.CreateEntry("data.csv").Open(), new UTF8Encoding(false));
			writer.Write(csv);
		}
		return zip.ToArray();
	}
}
