namespace StockSharp.Connectors.Tests;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.CryptoCom;
using StockSharp.Messages;

/// <summary>
/// CryptoCom publishes market data without credentials.
/// </summary>
/// <remarks>The public endpoints can return Cloudflare challenges to automated runners.</remarks>
[TestClass]
[RegionalLiveTests]
public class CryptoComMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CryptoComMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC_USDT",
		BoardCode = BoardCodes.CryptoCom,
	};
}
