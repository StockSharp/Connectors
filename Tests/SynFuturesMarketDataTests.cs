namespace StockSharp.Connectors.Tests;

using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.SynFutures;
using StockSharp.SynFutures.Native;

/// <summary>
/// SynFutures publishes market data without credentials.
/// </summary>
[TestClass]
public class SynFuturesMarketDataTests : LiveMarketDataTestBase
{
	/// <summary>Require a listed market. Errors and malformed or unusable entries must still fail.</summary>
	[TestInitialize]
	public async Task RequireListedMarkets()
	{
		using var adapter = new SynFuturesMessageAdapter(new IncrementalIdGenerator());
		using var client = new SynFuturesApiClient(adapter.ApiEndpoint, adapter.Origin);

		if (await client.GetMarketsAsync(CancellationToken) is [])
			Inconclusive("SynFutures reports an empty market list on Base.");
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new SynFuturesMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USDC",
		BoardCode = BoardCodes.SynFutures,
	};
}
