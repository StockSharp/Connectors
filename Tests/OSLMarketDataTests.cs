namespace StockSharp.Connectors.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.OSL;

/// <summary>
/// Checks ProTrade HKD data, historical candles and the exact book returned by the exchange.
/// </summary>
[TestClass]
public class OSLMarketDataTests : LiveMarketDataTestBase
{
	private BookHandler _handler;

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter()
	{
		_handler = new(TestSecurityId.SecurityCode) { AllowAutoRedirect = false };
		return new OSLMessageAdapter(new IncrementalIdGenerator(), _handler, null);
	}

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTCHKD",
		BoardCode = BoardCodes.OSL,
	};

	/// <summary>Bid and ask sizes come from the public ticker stream.</summary>
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task StreamingLevel1() => RunAsync(async harness =>
	{
		var result = await harness.SubscribeAsync<Level1ChangeMessage>(
			DataType.Level1, TestSecurityId, null,
			m => m.Changes.ContainsKey(Level1Fields.BestBidVolume) && m.Changes.ContainsKey(Level1Fields.BestAskVolume),
			DataTimeout, CancellationToken);

		CheckData(result, "streaming ticker");
		AreEqual(TestSecurityId, result.Data.SecurityId);
		AreEqual(result.TransactionId, result.Data.OriginalTransactionId);
		IsTrue((decimal)result.Data.Changes[Level1Fields.BestBidVolume] > 0);
		IsTrue((decimal)result.Data.Changes[Level1Fields.BestAskVolume] > 0);
	});

	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public override Task Candles() => RunAsync(async harness =>
	{
		var end = new DateTime(2026, 12, 31, 8, 0, 0, DateTimeKind.Utc);
		var from = end - CandleTimeFrame.Multiply(CandlesDepth);
		var result = await harness.SubscribeAsync<TimeFrameCandleMessage>(
			CandleTimeFrame.TimeFrame(), TestSecurityId, message =>
			{
				message.From = from;
				message.To = end - CandleTimeFrame;
			}, null, DataTimeout, CancellationToken);

		CheckData(result, "historical candles");
		var candle = result.Data;
		var last = ResetTimeOrder();
		Validate(candle, TestSecurityId, from, end - CandleTimeFrame, ref last);
		AreEqual(CandleTimeFrame, candle.TypedArg);
		AreEqual(CandleStates.Finished, candle.State);
	});

	// Capture the REST snapshot used by the adapter. A second request may see different levels.
	private sealed class BookHandler(string symbol) : HttpClientHandler
	{
		public JObject Snapshot { get; private set; }
		public int Requests { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var endpoint = $"https://trade-hk.osl.com/api/v5/order/depth?symbol={symbol}&limit=15";
			if (request.RequestUri.AbsoluteUri != endpoint)
				return await base.SendAsync(request, cancellationToken);

			if (request.Method != HttpMethod.Get)
				throw new InvalidOperationException($"Unexpected OSL request: {request.Method} {request.RequestUri}.");

			Requests++;
			var response = await base.SendAsync(request, cancellationToken);
			if (!response.IsSuccessStatusCode)
				return response;

			try
			{
				await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, cancellationToken);
				Snapshot = JObject.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
				return response;
			}
			catch
			{
				response.Dispose();
				throw;
			}
		}
	}

	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public override Task OrderBook() => RunAsync(async harness =>
	{
		var result = await harness.SubscribeAsync<QuoteChangeMessage>(
			DataType.MarketDepth, TestSecurityId, message => message.MaxDepth = 15,
			null, DataTimeout, CancellationToken);

		CheckData(result, "order book snapshot");
		IsNotNull(_handler.Snapshot);
		IsTrue(result.Data.Bids.Length > 0);
		IsTrue(result.Data.Asks.Length > 0);
		CheckSnapshot(_handler.Snapshot, result.Data, result.TransactionId);
	});

	/// <summary>Live snapshots must advance beyond the single REST response.</summary>
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task StreamingOrderBook() => RunAsync(async harness =>
	{
		var id = harness.Adapter.TransactionIdGenerator.GetNextId();
		var reader = harness.CreateReader();
		harness.Post(new MarketDataMessage
		{
			TransactionId = id,
			SecurityId = TestSecurityId,
			IsSubscribe = true,
			DataType2 = DataType.MarketDepth,
			MaxDepth = 15,
		}, CancellationToken);

		var first = await reader.WaitAsync<QuoteChangeMessage>(m => m.OriginalTransactionId == id, DataTimeout, CancellationToken);
		CheckSnapshot(_handler.Snapshot, first, id);
		var next = await reader.WaitAsync<QuoteChangeMessage>(m => m.OriginalTransactionId == id, DataTimeout, CancellationToken);
		AreEqual(TestSecurityId, next.SecurityId);
		AreEqual(QuoteChangeStates.SnapshotComplete, next.State);
		IsTrue(next.ServerTime > first.ServerTime);
		IsTrue(next.Bids.Length is > 0 and <= 15);
		IsTrue(next.Asks.Length is > 0 and <= 15);
		IsTrue(next.Bids[0].Price < next.Asks[0].Price);
		AreEqual(1, _handler.Requests);
	});

	/// <summary>Both populated and empty snapshots must preserve the identity and all levels.</summary>
	/// <param name="populated">Whether the exchange supplied both sides.</param>
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task OrderBookPreservesBothSides(bool populated)
	{
		var snapshot = populated
			? """{"symbol":"BTCHKD","lastUpdateId":53,"bids":[["0.321","7.2"],["0.320","15"]],"asks":[["0.322","5"],["0.325","9.4"]]}"""
			: """{"symbol":"BTCHKD","lastUpdateId":54,"bids":[],"asks":[]}""";
		var handler = new HistoryHttpHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(request.RequestUri.PathAndQuery switch
			{
				"/api/v5/symbols" => """[{"symbol":"BTCHKD","status":"1","retailAvailable":true}]""",
				"/api/v5/order/depth?symbol=BTCHKD&limit=15" => snapshot,
				_ => throw new InvalidOperationException(request.RequestUri.PathAndQuery),
			}),
		});
		await using var harness = new MarketDataTestHarness(new OSLMessageAdapter(new IncrementalIdGenerator(), handler, () => new OSLTestSocket()));
		await harness.ConnectAsync(TimeSpan.FromSeconds(3), CancellationToken);
		var result = await harness.SubscribeAsync<QuoteChangeMessage>(
			DataType.MarketDepth, TestSecurityId, message => message.MaxDepth = 15,
			null, TimeSpan.FromSeconds(3), CancellationToken);

		CheckData(result, "order book snapshot");
		AreEqual(populated ? 2 : 0, result.Data.Bids.Length);
		AreEqual(populated ? 2 : 0, result.Data.Asks.Length);
		CheckSnapshot(JObject.Parse(snapshot), result.Data, result.TransactionId);
	}

	/// <summary>Rejects mismatched book contents or instrument identity.</summary>
	[TestMethod]
	public void EmptyBookRequiresAnEmptySnapshotForTheRequestedSymbol()
	{
		var book = new QuoteChangeMessage
		{
			SecurityId = TestSecurityId,
			OriginalTransactionId = 42,
			State = QuoteChangeStates.SnapshotComplete,
			ServerTime = DateTime.UtcNow,
			Bids = [],
			Asks = [],
		};
		var empty = JObject.Parse("""{"symbol":"BTCHKD","lastUpdateId":53,"bids":[],"asks":[]}""");
		var populated = JObject.Parse("""{"symbol":"BTCHKD","lastUpdateId":53,"bids":[["0.321","7.2"]],"asks":[]}""");

		CheckSnapshot(empty, book, 42);
		Throws<AssertFailedException>(() => CheckSnapshot(populated, book, 42));
		book.SecurityId = new() { SecurityCode = "BTCUSD", BoardCode = BoardCodes.OSL };
		Throws<AssertFailedException>(() => CheckSnapshot(empty, book, 42));
	}

	private void CheckSnapshot(JObject snapshot, QuoteChangeMessage book, long transactionId)
	{
		IsNotNull(snapshot);
		AreEqual(transactionId, book.OriginalTransactionId);
		AreEqual(QuoteChangeStates.SnapshotComplete, book.State);
		var last = ResetTimeOrder();
		Validate(book, TestSecurityId, DateTime.UnixEpoch, DateTime.UtcNow, ref last);
		AreEqual(TestSecurityId.SecurityCode, (string)snapshot["symbol"]);
		IsTrue((long)snapshot["lastUpdateId"] > 0);

		CheckLevels((JArray)snapshot["bids"], book.Bids);
		CheckLevels((JArray)snapshot["asks"], book.Asks);

		static void CheckLevels(JArray levels, QuoteChange[] quotes)
		{
			IsNotNull(levels);
			AreEqual(levels.Count, quotes.Length);
			for (var i = 0; i < levels.Count; i++)
			{
				AreEqual((decimal)levels[i][0], quotes[i].Price);
				AreEqual((decimal)levels[i][1], quotes[i].Volume);
			}
		}
	}
}
