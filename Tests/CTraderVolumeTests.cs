namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.cTrader;
using StockSharp.cTrader.Native;
using StockSharp.cTrader.Native.Model;

[TestClass]
[CLSCompliant(false)]
public class CTraderVolumeTests : BaseTestClass
{
	[TestMethod]
	public void OrderVolumesUseExactHundredths()
	{
		AreEqual(175L, 1.75m.ToOrderVolume());
		AreEqual(1L, 0.01m.ToOrderVolume());
		Throws<ArgumentOutOfRangeException>(() => 0.005m.ToOrderVolume());
		Throws<ArgumentOutOfRangeException>(() => 1.999m.ToOrderVolume());
		Throws<ArgumentOutOfRangeException>(() => decimal.MaxValue.ToOrderVolume());
	}

	[TestMethod]
	public void SymbolStepVolumeIsIndependentOfPricePrecision()
	{
		var symbol = new ProtoOASymbol { SymbolId = 42, Digits = 5, StepVolume = 25, MinVolume = 50, LotSize = 10000000 };
		var security = symbol.ToSecurity(1, "EURUSD", "EUR/USD");
		AreEqual(0.25m, security.VolumeStep);
		AreEqual(0.50m, security.MinVolume);
		AreEqual(100000m, security.Multiplier);
		AreEqual(0.00001m, security.PriceStep);
	}

	[TestMethod]
	public void TickVolumeIsNotACentAmount()
	{
		var bar = new ProtoOATrendbar { Volume = 137, Low = 123456, DeltaHigh = 37, DeltaOpen = 13, DeltaClose = 3 };
		foreach (var state in new[] { CandleStates.Finished, CandleStates.Active })
		{
			var candle = bar.ToCandle(5, state);
			AreEqual(137m, candle.TotalVolume);
			AreEqual(137, candle.TotalTicks);
			AreEqual(1.23456m, candle.LowPrice);
			AreEqual(1.23469m, candle.OpenPrice);
			AreEqual(1.23493m, candle.HighPrice);
			AreEqual(1.23459m, candle.ClosePrice);
			AreEqual(state, candle.State);
		}

		bar.Volume = (long)int.MaxValue + 1;
		var large = bar.ToCandle(5, CandleStates.Finished);
		AreEqual(2147483648m, large.TotalVolume);
		IsNull(large.TotalTicks);
	}

	[TestMethod]
	public void DepthUpdatesAndDeletesMatchSpotPrices()
	{
		var spot = new ProtoOASpotEvent { SymbolId = 42, Bid = 123456, Ask = 123459 }.ToLevel1();
		AreEqual(1.23456m, spot.Changes[Level1Fields.BestBidPrice]);
		AreEqual(1.23459m, spot.Changes[Level1Fields.BestAskPrice]);
		IsFalse(spot.Changes.ContainsKey(Level1Fields.ClosePrice));

		var quotes = new Dictionary<ulong, (Sides side, ulong price)>();
		var depth = new ProtoOADepthEvent { SymbolId = 42 };
		depth.NewQuotes.Add(new ProtoOADepthQuote { Id = 7, Bid = 123456, Size = 175 });
		depth.NewQuotes.Add(new ProtoOADepthQuote { Id = 8, Ask = 123459, Size = 25 });
		var book = depth.ToOrderBook(quotes, true);
		AreEqual(1.23456m, book.Bids[0].Price);
		AreEqual(1.75m, book.Bids[0].Volume);
		AreEqual(1.23459m, book.Asks[0].Price);
		AreEqual(0.25m, book.Asks[0].Volume);

		var remove = new ProtoOADepthEvent { SymbolId = 42 };
		remove.DeletedQuotes.Add(7);
		var update = remove.ToOrderBook(quotes, false);
		AreEqual(book.Bids[0].Price, update.Bids[0].Price);
		AreEqual(0m, update.Bids[0].Volume);
	}

	[TestMethod]
	public void PartialFillPublishesTheExecutedQuantity()
	{
		var deal = new ProtoOADeal { SymbolId = 42, Volume = 500, FilledVolume = 125, CreateTimestamp = 1700000000000 };
		var execution = deal.ToExecution(1);
		AreEqual(1.25m, execution.TradeVolume);
		AreEqual(3.75m, execution.Balance);
	}

	private static ProtoOAPosition Position(long id, long amount, double price = 100, bool closed = false)
		=> new()
		{
			PositionId = id,
			PositionStatus = closed ? ProtoOAPositionStatus.PositionStatusClosed : ProtoOAPositionStatus.PositionStatusOpen,
			Price = price,
			TradeData = new()
			{
				SymbolId = 42,
				Volume = Math.Abs(amount),
				TradeSide = amount < 0 ? ProtoOATradeSide.Sell : ProtoOATradeSide.Buy,
			},
		};

	private static decimal Volume(PositionChangeMessage change)
		=> (decimal)change.Changes[PositionChangeTypes.CurrentValue];

	[TestMethod]
	public void PositionEventsReplaceEarlierSnapshotsByAccountAndPositionId()
	{
		using var adapter = new cTraderMessageAdapter(new IncrementalIdGenerator());
		AreEqual(1.75m, Volume(adapter.ApplyPosition(1, Position(10, 175))));
		AreEqual(1.75m, Volume(adapter.ApplyPosition(1, Position(10, 175))));
		AreEqual(-3m, Volume(adapter.ApplyPosition(2, Position(10, -300))));
		AreEqual(1.25m, Volume(adapter.ApplyPosition(1, Position(10, 125))));
		AreEqual(0.75m, Volume(adapter.ApplyPosition(1, Position(11, -50))));
		AreEqual(-0.5m, Volume(adapter.ApplyPosition(1, Position(10, 125, closed: true))));
		AreEqual(0m, Volume(adapter.ApplyPosition(1, Position(11, 0, closed: true))));
	}

	[TestMethod]
	public void ReconcileUsesVolumeWeightedPricesAndClearsMissingPositions()
	{
		using var adapter = new cTraderMessageAdapter(new IncrementalIdGenerator());
		var snapshot = new ProtoOAReconcileRes { CtidTraderAccountId = 1 };
		snapshot.Position.Add(Position(10, -125, 100));
		snapshot.Position.Add(Position(11, -375, 120));
		var change = adapter.ReconcilePositions(42, snapshot).Single();
		AreEqual(-5m, Volume(change));
		AreEqual(115m, change.Changes[PositionChangeTypes.AveragePrice]);
		AreEqual(-5m, Volume(adapter.ApplyPosition(1, Position(11, -375, 120))));
		snapshot.Position.Clear();
		AreEqual(0m, Volume(adapter.ReconcilePositions(43, snapshot).Single()));
		AreEqual(1m, Volume(adapter.ApplyPosition(1, Position(12, 100))));
	}

	[TestMethod]
	public void CommissionAndMarginUseMoneyDigitsIndependentlyOfVolume()
	{
		var deal = new ProtoOADeal { SymbolId = 42, Volume = 175, FilledVolume = 175, Commission = -50000, MoneyDigits = 5 };
		var trade = deal.ToExecution(1);
		AreEqual(-0.5m, trade.Commission);
		AreEqual(1.75m, trade.TradeVolume);

		using var adapter = new cTraderMessageAdapter(new IncrementalIdGenerator());
		var pos = Position(10, 175);
		pos.MoneyDigits = 4;
		pos.UsedMargin = 123456;
		pos.Commission = -1200;
		var change = adapter.ApplyPosition(1, pos);
		AreEqual(1.75m, Volume(change));
		AreEqual(12.3456m, change.Changes[PositionChangeTypes.OrdersMargin]);
		AreEqual(-0.12m, change.Changes[PositionChangeTypes.Commission]);

		pos.ClearMoneyDigits();
		pos.Commission = -12;
		AreEqual(-0.12m, adapter.ApplyPosition(1, pos).Changes[PositionChangeTypes.Commission]);
	}
}
