namespace StockSharp.Connectors.Tests;

using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.HashKey;
using StockSharp.HashKey.Native;
using StockSharp.HashKey.Native.Model;
using StockSharp.Messages;

/// <summary>
/// HashKey publishes market data without credentials.
/// </summary>
[TestClass]
public class HashKeyMarketDataTests : LiveMarketDataTestBase
{
	private string _symbol = "BTCUSDT";

	/// <summary>Keep checking the catalog while spot trading is suspended on Global.</summary>
	[TestInitialize]
	public async Task RequireSpotTrading()
	{
		using var adapter = (HashKeyMessageAdapter)CreateAdapter();
		using var client = new HashKeyRestClient(adapter.RestEndpoint, null, null);
		var info = await client.GetExchangeInfoAsync(new(), CancellationToken);
		IsTrue(info.Site.EqualsIgnoreCase("BMA"), $"Unexpected HashKey site: {info.Site}.");
		IsNotNull(info.Symbols);
		if (info.Symbols.Length == 0)
			Inconclusive("HashKey Global lists no spot markets.");

		if (info.Symbols.Any(s => s.Symbol == _symbol && s.Status == HashKeyTradingStatuses.Trading))
			return;

		if (TestContext.TestName == nameof(Securities))
		{
			_symbol = info.Symbols.First().Symbol;
			return;
		}

		var tickers = await client.GetTickersAsync(new() { InstrumentType = HashKeyInstrumentTypes.Spot }, CancellationToken);
		if (tickers.All(t => t.Volume == 0))
			Inconclusive("HashKey Global has no spot trading volume and the test pair is unavailable.");

		var listed = info.Symbols.Where(s => s.Status == HashKeyTradingStatuses.Trading).Select(s => s.Symbol).ToHashSet();
		_symbol = tickers.Where(t => listed.Contains(t.Symbol)).MaxBy(t => t.QuoteVolume).Symbol;
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new HashKeyMessageAdapter(new IncrementalIdGenerator())
	{
		Sections = [HashKeySections.Spot],
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = _symbol,
		BoardCode = BoardCodes.HashKey,
	};
}
