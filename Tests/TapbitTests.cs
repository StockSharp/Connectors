namespace StockSharp.Connectors.Tests;

using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Tapbit;
using StockSharp.Messages;

/// <summary>Anonymous market data checks for Tapbit.</summary>
[TestClass]
[RegionalLiveTests]
public class TapbitTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new TapbitMessageAdapter(new IncrementalIdGenerator())
		{
			Sections = TapbitSections.Spot,
		};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USDT",
		BoardCode = BoardCodes.Tapbit,
	};

	/// <summary>Do not mistake the initial HTTP snapshot for a working subscription.</summary>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task MarketSubscriptionsContinueAfterInitialSnapshot() => RunAsync(async harness =>
	{
		var tickerUpdates = 0;
		var bookUpdates = 0;

		var ticker = await harness.SubscribeAsync<Level1ChangeMessage>(
			DataType.Level1, TestSecurityId, null,
			message => message.Changes.Count > 0 && ++tickerUpdates >= 3,
			DataTimeout, CancellationToken);
		CheckData(ticker, "subsequent ticker updates");

		var book = await harness.SubscribeAsync<QuoteChangeMessage>(
			DataType.MarketDepth, TestSecurityId, null,
			message => (message.Bids.Length > 0 || message.Asks.Length > 0) && ++bookUpdates >= 3,
			DataTimeout, CancellationToken);
		CheckData(book, "subsequent order book updates");
	});
}
