namespace StockSharp.Connectors.Tests;

using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.MoexLchi;

[TestClass]
public class MoexLchiArchiveTests : HistoryTestBase
{
	[TestMethod]
	public void ContestArchivePreservesTimeDirectionAndQuantity()
	{
		// https://ftp.moex.com/pub/info/stats_contest/2023/20231006/1_314685.zip
		using var archive = typeof(MoexLchiArchiveTests).Assembly.GetManifestResourceStream("MoexLchi.20231006");
		var trades = CompetitionYear.ReadTrades(archive, "KhlebalinK");

		AreEqual(215, trades.Length);
		AreEqual(new DateTime(2023, 10, 6, 7, 8, 0, DateTimeKind.Utc), trades[0].ServerTime);
		AreEqual("ROLO", trades[0].SecurityId.SecurityCode);
		AreEqual("KhlebalinK", trades[0].PortfolioName);
		AreEqual(1.62910m, trades[0].TradePrice);
		AreEqual(7000m, trades[0].TradeVolume);
		AreEqual(Sides.Buy, trades[0].Side);
		AreEqual(1.62330m, trades[1].TradePrice);
		AreEqual(7000m, trades[1].TradeVolume);
		AreEqual(Sides.Sell, trades[1].Side);
	}
}
