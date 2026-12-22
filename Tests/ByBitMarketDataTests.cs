namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Logging;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.ByBit;
using StockSharp.ByBit.Native;
using StockSharp.ByBit.Native.Model;
using StockSharp.Messages;

/// <summary>
/// ByBit publishes market data without credentials.
/// </summary>
[TestClass]
[CLSCompliant(false)]
[RegionalLiveTests(nameof(ByBitMarketDataTests.Securities))]
[RegionalLiveTests(nameof(ByBitMarketDataTests.Candles))]
[RegionalLiveTests(nameof(ByBitMarketDataTests.ASpotInstrumentSaysHowManyDecimalsItsPricesHave))]
[RegionalLiveTests(nameof(ByBitMarketDataTests.ADayOfCandlesFromDaysAgo))]
public class ByBitMarketDataTests : LiveMarketDataTestBase
{
	/// <summary>An unsupported policy leaves the order visible and preserves the rest of the batch.</summary>
	/// <param name="subscription">Order lookup id or zero for a streaming update.</param>
	/// <param name="policy">Unsupported time in force.</param>
	[TestMethod]
	[DataRow(42L, "RPI")]
	[DataRow(0L, "NewPolicy")]
	public async Task UnrecognizedTimeInForceDoesNotInterruptOrders(long subscription, string policy)
	{
		using var adapter = new ByBitMessageAdapter(new IncrementalIdGenerator()) { Key = "test".Secure() };
		var messages = new List<ExecutionMessage>();
		var warnings = new List<string>();
		adapter.Log += log =>
		{
			if (log.Level == LogLevels.Warning)
				warnings.Add(log.Message);
		};
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is ExecutionMessage execution)
				messages.Add(execution);
			return default;
		};

		var orders = JsonConvert.DeserializeObject<Order[]>($$"""
			[{"orderId":"a","orderLinkId":"1","symbol":"BTCUSDT","orderType":"Limit","timeInForce":"{{policy}}"},
			 {"orderId":"b","orderLinkId":"2","symbol":"BTCUSDT","orderType":"Limit","timeInForce":"IOC"},
			 {"orderId":"c","orderLinkId":"3","symbol":"BTCUSDT","orderType":"Limit","timeInForce":"PostOnly"}]
			""");
		await adapter.ProcessOrdersAsync(subscription, orders, CancellationToken);

		AreEqual(3, messages.Count);
		IsNull(messages[0].TimeInForce);
		AreEqual("b", messages[1].OrderStringId);
		AreEqual(TimeInForce.CancelBalance, messages[1].TimeInForce);
		AreEqual(true, messages[2].PostOnly);
		IsTrue(warnings.Single().Contains(policy, StringComparison.Ordinal));
	}

	[TestMethod]
	[DataRow(20000, CandleStates.Active)]
	[DataRow(59999, CandleStates.Active)]
	[DataRow(60000, CandleStates.Finished)]
	[DataRow(120000, CandleStates.Finished)]
	public void RestCandlesKeepTheirFormingState(int elapsedMilliseconds, CandleStates expected)
	{
		var open = new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
		var candle = JsonConvert.DeserializeObject<Kline>(JsonConvert.SerializeObject(new object[]
		{
			(long)open.ToUnix(false), "100", "110", "90", "105", "12.5", "1300",
		}));
		var subscription = new MarketDataMessage { TransactionId = 42, DataType2 = TimeSpan.FromMinutes(1).TimeFrame() };

		var message = candle.ToCandleMessage(subscription, open.AddMilliseconds(elapsedMilliseconds));

		AreEqual(expected, message.State);
		AreEqual(open, message.OpenTime);
		AreEqual(105m, message.ClosePrice);
		AreEqual(12.5m, message.TotalVolume);
	}

	[TestMethod]
	public void RestMonthlyCandleClosesAtTheCalendarBoundary()
	{
		var open = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc);
		var candle = new Kline { OpenTime = (long)open.ToUnix(false) };
		var subscription = new MarketDataMessage { DataType2 = TimeSpan.FromDays(30).TimeFrame() };

		AreEqual(CandleStates.Active, candle.ToCandleMessage(subscription, open.AddMonths(1).AddMilliseconds(-1)).State);
		AreEqual(CandleStates.Finished, candle.ToCandleMessage(subscription, open.AddMonths(1)).State);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new ByBitMessageAdapter(new IncrementalIdGenerator())
	{
		Sections = [ByBitSections.Spot],
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTCUSDT",
		BoardCode = BoardCodes.ByBit,
	};

	/// <summary>
	/// A spot instrument says how many decimals its prices have.
	/// </summary>
	/// <remarks>
	/// The venue gives a price scale for its derivatives alone, so its spot instruments came without one, and a
	/// product that checks for it - Hydra marks such an instrument as not set up - took them for broken.
	/// </remarks>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000)]
	public Task ASpotInstrumentSaysHowManyDecimalsItsPricesHave() => RunAsync(async harness =>
	{
		var result = await harness.LookupSecuritiesAsync(SecuritiesLookup, SecuritiesLimit, SecuritiesTimeout, CancellationToken);

		var instrument = result.Securities.Single(security => security.SecurityId == TestSecurityId);

		IsNotNull(instrument.PriceStep, "The instrument has no price step.");
		AreEqual(instrument.PriceStep.Value.GetCachedDecimals(), instrument.Decimals);
	});

	/// <summary>
	/// A session let go after a disconnect ends without errors.
	/// </summary>
	/// <remarks>
	/// The reset that follows a disconnect asked every socket, closed by then, to close again, and each one answered
	/// with an error: a product that looked instruments up and let the connection go showed one per section.
	/// </remarks>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000)]
	public Task ASessionLetGoAfterADisconnectEndsWithoutErrors() => RunAsync(async harness =>
	{
		await harness.DisconnectAsync(ConnectTimeout, CancellationToken);

		var reader = harness.CreateReader();
		await harness.Adapter.SendInMessageAsync(new ResetMessage(), CancellationToken);
		await reader.WaitAsync<ResetMessage>(null, ConnectTimeout, CancellationToken);

		AreEqual(0, harness.Errors.Length, string.Join(Environment.NewLine, harness.Errors.Select(error => error.Message)));
	});

	/// <summary>
	/// An options socket stays open while the host sends no time messages.
	/// </summary>
	/// <remarks>
	/// The venue closes an options connection that has heard nothing from the client for about half a minute - the pong
	/// frames a client sends to keep a connection alive do not count there - and a host sends no time message for as
	/// long as it keeps sending requests of its own: the socket has to keep itself alive.
	/// </remarks>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000)]
	public async Task AnOptionsSocketStaysOpenWithoutTimeMessages()
	{
		var adapter = new ByBitMessageAdapter(new IncrementalIdGenerator())
		{
			Sections = [ByBitSections.Options],
			HeartbeatInterval = TimeSpan.Zero,
		};

		adapter.RemoveTransactionalSupport();

		await using var harness = new MarketDataTestHarness(adapter);

		await harness.ConnectAsync(ConnectTimeout, CancellationToken);

		var lost = await harness.CreateReader().TryWaitAsync<ConnectionLostMessage>(null, TimeSpan.FromSeconds(50), CancellationToken);

		await harness.DisconnectAsync(ConnectTimeout, CancellationToken);

		IsNull(lost, "The venue closed the options socket.");
		AreEqual(0, harness.Errors.Length, string.Join(Environment.NewLine, harness.Errors.Select(error => error.Message)));
	}

	/// <summary>
	/// A day of minute candles from before the latest thousand of them.
	/// </summary>
	/// <remarks>
	/// The venue starts a page of candles at the moment it is given only when the moment is sent under the name it
	/// knows. Sent under another, it is ignored and the latest thousand come back - every one of them after a day that
	/// is days old, so the day came back empty.
	/// </remarks>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000)]
	public Task ADayOfCandlesFromDaysAgo() => RunAsync(async harness =>
	{
		var from = DateTime.UtcNow.Date.AddDays(-3);
		var to = from.AddDays(1);

		var result = await harness.SubscribeAsync<TimeFrameCandleMessage>(
			TimeSpan.FromMinutes(1).TimeFrame(), TestSecurityId,
			mdMsg =>
			{
				mdMsg.From = from;
				mdMsg.To = to;
			},
			null,
			DataTimeout, CancellationToken);

		CheckData(result, "candles");

		AreEqual(from, result.Data.OpenTime, "The first candle is not the first minute of the day asked for.");
	});
}
