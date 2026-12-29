namespace StockSharp.Connectors.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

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

	private protected override async Task ConnectAsync(MarketDataTestHarness harness)
	{
		try
		{
			await base.ConnectAsync(harness);
		}
		catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden &&
			ex.Message.Contains("<!doctype html>", StringComparison.OrdinalIgnoreCase) &&
			Env(LiveTestAccess.RegionalOptInVariable) != "1")
		{
			Inconclusive($"Orderly Network denied this runner access to the public markets endpoint (HTML 403). Set {LiveTestAccess.RegionalOptInVariable}=1 to require access.");
		}
	}

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "PERP_BTC_USDC",
		BoardCode = BoardCodes.OrderlyNetwork,
	};
}
