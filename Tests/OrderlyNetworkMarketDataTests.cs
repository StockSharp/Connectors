namespace StockSharp.Connectors.Tests;

using System;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.OrderlyNetwork;

/// <summary>
/// OrderlyNetwork publishes market data without credentials.
/// </summary>
[TestClass]
public class OrderlyNetworkMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new OrderlyNetworkMessageAdapter(new IncrementalIdGenerator());

	private protected override bool IsPublicFeedBlocked(Exception error) => IsHtmlForbidden(error);

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "PERP_BTC_USDC",
		BoardCode = BoardCodes.OrderlyNetwork,
	};
}
