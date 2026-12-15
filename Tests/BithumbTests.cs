namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Bithumb;
using StockSharp.Messages;

/// <summary>Anonymous market data checks for Bithumb.</summary>
[TestClass]
[RegionalLiveTests]
public class BithumbTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new BithumbMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/KRW",
		BoardCode = BoardCodes.Bithumb,
	};

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task HistoryCrossesTwoPagesAtTheUtcBoundary() => RunAsync(async harness =>
	{
		var end = new DateTime(2026, 12, 9, 23, 59, 0, DateTimeKind.Utc);
		var count = 0;
		var previous = DateTime.MinValue;
		var result = await harness.SubscribeAsync<TimeFrameCandleMessage>(
			TimeSpan.FromMinutes(1).TimeFrame(), TestSecurityId,
			m =>
			{
				m.From = end.AddDays(-1);
				m.To = end;
				m.Count = 201;
			},
			m =>
			{
				IsTrue(m.OpenTime > previous);
				IsTrue(m.OpenTime >= end.AddDays(-1) && m.OpenTime <= end);
				previous = m.OpenTime;
				return ++count == 201;
			}, DataTimeout, CancellationToken);
		CheckData(result, "201 historical candles");
		AreEqual(end, result.Data.OpenTime);
		AreEqual(DateTimeKind.Utc, result.Data.OpenTime.Kind);
	});
}
