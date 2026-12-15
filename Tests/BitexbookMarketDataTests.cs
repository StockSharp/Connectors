namespace StockSharp.Connectors.Tests;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Bitexbook;
using StockSharp.Messages;

/// <summary>Anonymous Bitexbook market data checks for runners with access to the public API.</summary>
[TestClass]
[RegionalLiveTests]
public class BitexbookMarketDataTests : LiveOrderLogTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new BitexbookMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override DataType[] SkippedDataTypes => [DataType.Ticks, DataType.Level1, DataType.MarketDepth];

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USDT",
		BoardCode = BoardCodes.Bitexbook,
	};
}
