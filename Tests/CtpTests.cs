namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Logging;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Ctp;
using StockSharp.Ctp.Native;
using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class CtpTests : BaseTestClass
{
	[TestMethod]
	public void DepthPublishesDecimalVolumes()
	{
		var depth = new CtpNativeDepth
		{
			Volume = 134,
			BidVolumes = [12],
			AskVolumes = [9],
			LastPrice = 90000.25,
		};

		var level1 = CtpMessageAdapter.CreateLevel1(depth, default, DateTime.UtcNow, 1, 4);
		HistoryTestBase.ValidateChangeTypes(level1);

		AreEqual(134m, level1.TryGetDecimal(Level1Fields.Volume));
		AreEqual(4m, level1.TryGetDecimal(Level1Fields.LastTradeVolume));
		AreEqual(12m, level1.TryGetDecimal(Level1Fields.BestBidVolume));
		AreEqual(9m, level1.TryGetDecimal(Level1Fields.BestAskVolume));
		AreEqual(90000.25m, level1.TryGetDecimal(Level1Fields.LastTradePrice));
	}

	[TestMethod]
	[DataRow(false, 0, 0)]
	[DataRow(false, 15, 2)]
	[DataRow(true, 12, 3)]
	public void PositionPublishesDecimalBalancesIncludingZero(bool shortSide, int amount, int frozen)
	{
		using var adapter = new CtpMessageAdapter(new IncrementalIdGenerator()) { InvestorId = "test" };
		var native = new CtpNativePosition
		{
			InstrumentId = "cu2701",
			ExchangeId = "SHFE",
			Direction = (int)(shortSide ? CtpPositionDirections.Short : CtpPositionDirections.Long),
			Position = amount,
			LongFrozen = shortSide ? 0 : frozen,
			ShortFrozen = shortSide ? frozen : 0,
		};

		var position = adapter.CreatePosition(native, 1);
		HistoryTestBase.ValidateChangeTypes(position);

		AreEqual((decimal)amount, position.TryGetDecimal(PositionChangeTypes.CurrentValue));
		AreEqual((decimal)amount, position.TryGetDecimal(PositionChangeTypes.CurrentValueInLots));
		AreEqual((decimal)frozen, position.TryGetDecimal(PositionChangeTypes.BlockedValue));
	}

	[TestMethod]
	public async Task SettingsRoundTripRestoresLogLevelAndConnection()
	{
		using var source = new CtpMessageAdapter(new IncrementalIdGenerator())
		{
			BrokerId = "broker",
			InvestorId = "investor",
			MarketDataAddress = "tcp://market.test:3001",
			TraderAddress = "tcp://trade.test:3002",
			ProductionMode = false,
			QueryInterval = TimeSpan.FromSeconds(3),
		};

		foreach (var level in Enum.GetValues<LogLevels>())
		{
			source.LogLevel = level;
			var settings = await source.SaveAsync(CancellationToken);
			using var restored = new CtpMessageAdapter(new IncrementalIdGenerator());
			await restored.LoadAsync(settings, CancellationToken);
			AreEqual(level, restored.LogLevel);
			AreEqual(source.BrokerId, restored.BrokerId);
			AreEqual(source.InvestorId, restored.InvestorId);
			AreEqual(source.MarketDataAddress, restored.MarketDataAddress);
			AreEqual(source.TraderAddress, restored.TraderAddress);
			AreEqual(source.ProductionMode, restored.ProductionMode);
			AreEqual(source.QueryInterval, restored.QueryInterval);
		}
	}
}
