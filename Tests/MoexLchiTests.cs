namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.MoexLchi;

/// <summary>Anonymous MOEX contest trade archives over FTP.</summary>
[TestClass]
[RegionalLiveTests]
public class MoexLchiTests : HistoryTestBase
{
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task ArchiveListsTradingDayAndParticipant()
	{
		using var adapter = new MoexLchiMessageAdapter(new IncrementalIdGenerator());
		var archive = new CompetitionYear(new DateTime(2023, 1, 1), adapter.FtpHost);
		IsTrue((await archive.GetDays(CancellationToken)).Contains(new DateTime(2023, 10, 6)));
		IsTrue((await archive.GetMembers(CancellationToken)).Contains("KhlebalinK"));
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task OrderLog()
	{
		var adapter = CreateAdapter<MoexLchiMessageAdapter>();
		var subscription = new MarketDataMessage
		{
			IsSubscribe = true,
			DataType2 = DataType.OrderLog,
			From = new DateTime(2023, 10, 6, 7, 8, 0, DateTimeKind.Utc),
			To = new DateTime(2023, 10, 6, 7, 15, 0, DateTimeKind.Utc),
			Class = "KhlebalinK",
			Count = 1,
		};
		var received = 0;
		await foreach (var trade in Download<ExecutionMessage>(adapter, subscription).WithCancellation(CancellationToken))
		{
			AreEqual(DataType.OrderLog, trade.DataTypeEx);
			IsGreater(trade.TradePrice ?? 0, 0m);
			IsFalse(trade.SecurityId.SecurityCode.IsEmpty());
			AreEqual(subscription.From.Value, trade.ServerTime);
			received++;
		}
		AreEqual(1, received);
	}
}
