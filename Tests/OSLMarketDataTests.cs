namespace StockSharp.Connectors.Tests;

using System;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.OSL;

/// <summary>
/// OSL publishes market data without credentials.
/// </summary>
[TestClass]
public class OSLMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new OSLMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "POLUSD",
		BoardCode = BoardCodes.OSL,
	};

	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public override Task Candles() => RunAsync(async harness =>
	{
		// OSL Global ended POL/USD trading on 31 December 2026 at 08:00 UTC.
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

	// Capture the exact REST snapshot consumed by the adapter. A second request could see a different book.
	private sealed class BookHandler(string symbol) : HttpClientHandler
	{
		public JObject Snapshot { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var endpoint = $"https://api.osl.com/openapi/v1/spot/market/orderbook?symbol={symbol}&limit=15";
			if (request.Method != HttpMethod.Get || request.RequestUri.AbsoluteUri != endpoint)
				throw new InvalidOperationException($"Unexpected OSL request: {request.Method} {request.RequestUri}.");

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
		var rest = typeof(OSLMessageAdapter).GetField("_restClient", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(harness.Adapter);
		var handler = new BookHandler(TestSecurityId.SecurityCode);
		var client = new HttpClient(handler);
		client.DefaultRequestHeaders.UserAgent.ParseAdd("StockSharp-OSL-Connector/1.0");
		HistoryHttpHandler.ReplaceClient(rest, client, "_http");

		var result = await harness.SubscribeAsync<QuoteChangeMessage>(
			DataType.MarketDepth, TestSecurityId, message => message.MaxDepth = 15,
			null, DataTimeout, CancellationToken);

		CheckData(result, "order book snapshot");
		IsNotNull(handler.Snapshot);
		AreEqual("00000", (string)handler.Snapshot["code"]);
		CheckSnapshot((JObject)handler.Snapshot["data"], result.Data, result.TransactionId);
	});

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task PopulatedOrderBookPreservesBothSides()
	{
		var snapshot = JObject.Parse("""
			{"ts":"1798704000123","bids":[["0.321","7.2"],["0.320","15"]],"asks":[["0.322","5"],["0.325","9.4"]]}
			""");
		await using var harness = new MarketDataTestHarness(CreateAdapter());
		var reader = harness.CreateReader();
		var send = typeof(OSLMessageAdapter).GetMethod("SendBookAsync", BindingFlags.Instance | BindingFlags.NonPublic);
		var book = snapshot.ToObject(send.GetParameters()[1].ParameterType);
		await (ValueTask)send.Invoke(harness.Adapter, [TestSecurityId.SecurityCode, book, 15, 42L, CancellationToken]);

		var message = await reader.WaitAsync<QuoteChangeMessage>(null, TimeSpan.FromSeconds(5), CancellationToken);
		AreEqual(2, message.Bids.Length);
		AreEqual(2, message.Asks.Length);
		CheckSnapshot(snapshot, message, 42);
	}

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
		var empty = JObject.Parse("""{"ts":"0","bids":[],"asks":[]}""");
		var populated = JObject.Parse("""{"ts":"0","bids":[["0.321","7.2"]],"asks":[]}""");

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
		var timestamp = (long)snapshot["ts"];
		IsTrue(timestamp >= 0);
		if (timestamp > 0)
			AreEqual(timestamp.FromUnix(false), book.ServerTime);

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
