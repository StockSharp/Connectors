namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.Deribit;
using StockSharp.Deribit.Native;
using StockSharp.Deribit.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Deribit publishes market data without credentials.
/// </summary>
[TestClass]
public class DeribitMarketDataTests : LiveMarketDataTestBase
{
	[TestMethod]
	[DataRow("BTC_USDC-25DEC26-47000-C", "option", "1", "0.01")]
	[DataRow("ETH_USDC-25DEC26-1500-P", "option", "1", "0.1")]
	[DataRow("BTC-PERPETUAL", "future", "10", "10")]
	[DataRow("BTC_USDC", "spot", "0.00000001", "0.00000001")]
	public void InstrumentLookupPreservesTradableVolumeSteps(string instrument, string kind, string contract, string amount)
	{
		using var adapter = new DeribitMessageAdapter(new IncrementalIdGenerator());
		var symbol = JsonConvert.DeserializeObject<Symbol>(
			$$"""{"instrument_name":"{{instrument}}","kind":"{{kind}}","contract_size":{{contract}},"min_trade_amount":{{amount}},"base_currency":"{{instrument[..3]}}"}""");

		var message = adapter.CreateSecurityMessage(symbol, 42);

		AreEqual(amount.To<decimal>(), message.MinVolume);
		AreEqual(amount.To<decimal>(), message.VolumeStep);
		AreEqual(42L, message.OriginalTransactionId);
	}

	[TestMethod]
	public void InstrumentWithoutMinimumUsesContractSizeForTheStepOnly()
	{
		using var adapter = new DeribitMessageAdapter(new IncrementalIdGenerator());
		var symbol = new Symbol { Instrument = "BTC-PERPETUAL", Kind = "future", BaseCurrency = "BTC", ContractSize = 10m };

		var message = adapter.CreateSecurityMessage(symbol, 42);

		IsNull(message.MinVolume);
		AreEqual(10m, message.VolumeStep);
	}

	[TestMethod]
	public void RepeatedSnapshotsAndChangesFollowTheFeed()
	{
		using var adapter = new DeribitMessageAdapter(new IncrementalIdGenerator());
		QuoteChangeMessage Decode(string type) => adapter.CreateBookMessage(JsonConvert.DeserializeObject<OrderBook>(
			$$"""{"instrument_name":"BTC_USDC-25DEC26-47000-C","type":"{{type}}","bids":[["new",23.5,0.125]],"asks":[]}"""));

		AreEqual(QuoteChangeStates.SnapshotComplete, Decode("snapshot").State);
		AreEqual(QuoteChangeStates.Increment, Decode("change").State);
		var second = Decode("snapshot");
		AreEqual(QuoteChangeStates.SnapshotComplete, second.State);
		AreEqual(0.125m, second.Bids.Single().Volume);
	}

	[TestMethod, Timeout(15000)]
	public async Task OptionUnderlyingComesFromTheCurrencySummary()
	{
		var calls = 0;
		await using var server = new HistoryHttpServer(() => ++calls == 1
			? """{"result":[{"instrument_name":"BTC_USDC-25DEC26-47000-C","kind":"option","base_currency":"BTC"},{"instrument_name":"BTC_USDC-25DEC26","kind":"future","base_currency":"BTC"},{"instrument_name":"ETH_USDC-25DEC26-3000-P","kind":"option","base_currency":"ETH"}]}"""
			: """{"result":[{"instrument_name":"BTC_USDC-25DEC26-47000-C","underlying_index":"BTC_USDC-25DEC26"}]}""", CancellationToken);
		using var client = new Deribit.Native.HttpClient(server.Address);
		var instruments = (await client.GetInstruments("USDC", CancellationToken)).ToArray();
		AreEqual("BTC_USDC-25DEC26", instruments[0].UnderlyingCode);
		AreEqual("BTC", instruments[1].UnderlyingCode);
		AreEqual("ETH", instruments[2].UnderlyingCode);
		AreEqual(2, calls);
		Contains("get_book_summary_by_currency", server.RequestTarget);
		Contains("currency=USDC", server.RequestTarget);
	}

	[TestMethod]
	[DataRow(20000, CandleStates.Active)]
	[DataRow(59999, CandleStates.Active)]
	[DataRow(60000, CandleStates.Finished)]
	[DataRow(120000, CandleStates.Finished)]
	public void HistoricalAndStreamingCandlesKeepTheirFormingState(int elapsedMilliseconds, CandleStates expected)
	{
		var open = new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
		var candle = JsonConvert.DeserializeObject<Ohlc>(JsonConvert.SerializeObject(new
		{
			tick = (long)open.ToUnix(false), open = 100, high = 110, low = 90, close = 105, volume = 12.5,
		}));

		var message = candle.ToCandleMessage(TimeSpan.FromMinutes(1), 42, open.AddMilliseconds(elapsedMilliseconds));

		AreEqual(expected, message.State);
		AreEqual(open, message.OpenTime);
		AreEqual(105m, message.ClosePrice);
		AreEqual(12.5m, message.TotalVolume);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new DeribitMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC-PERPETUAL",
		BoardCode = BoardCodes.Deribit,
	};
}
