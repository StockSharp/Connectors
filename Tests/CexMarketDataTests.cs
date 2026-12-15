namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Cex;
using StockSharp.Messages;

/// <summary>
/// Cex publishes market data without credentials.
/// </summary>
[TestClass]
public class CexMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CexMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USD",
		BoardCode = BoardCodes.Cex,
	};

	/// <inheritdoc />
	protected override DataType[] SkippedDataTypes => [DataType.CandleTimeFrame];

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(90000, CooperativeCancellation = true)]
	public async Task HistoryReturnsOnlyClosedDaysInTheRequestedRange()
	{
		SkipUnlessLive();
		var adapter = CreateAdapter();
		adapter.RemoveTransactionalSupport();
		var start = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
		var end = start.AddDays(1);
		var times = new List<DateTime>();
		await foreach (var candle in DownloadCandles(adapter, TestSecurityId, TimeSpan.FromDays(1), start, end).WithCancellation(CancellationToken))
		{
			Assert.IsTrue(candle.ClosePrice > 0);
			times.Add(candle.OpenTime);
		}
		CollectionAssert.AreEqual(new[] { start, end }, times);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ClosedPagesRespectIntradayBoundsAndCount()
	{
		await using var server = new HistoryHttpServer(() =>
			"""{"data1m":"[[86400,1,1,1,1,1],[86460,2,2,2,2,1],[86520,3,3,3,3,1],[86580,4,4,4,4,1]]"}""", CancellationToken);
		using var adapter = CreateAdapter();
		adapter.RemoveTransactionalSupport();
		using var client = new Cex.Native.HttpClient(server.Address.AbsoluteUri);
		typeof(CexMessageAdapter).GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(adapter, client);
		var prices = new List<decimal>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is TimeFrameCandleMessage candle)
				prices.Add(candle.ClosePrice);
			return default;
		};
		var start = DateTime.UnixEpoch.AddDays(1).AddMinutes(1);
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 18, DataType2 = TimeSpan.FromMinutes(1).TimeFrame(), SecurityId = TestSecurityId,
			IsSubscribe = true, From = start, To = start.AddMinutes(1), Count = 1,
		}, CancellationToken);
		CollectionAssert.AreEqual(new[] { 2m }, prices);
		Assert.AreEqual(1, server.RequestTimes.Count);
	}
}
