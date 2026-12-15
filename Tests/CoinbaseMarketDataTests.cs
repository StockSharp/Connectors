namespace StockSharp.Connectors.Tests;

using System;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.Coinbase;
using StockSharp.Coinbase.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Coinbase Advanced Trade publishes market data without credentials.
/// </summary>
[TestClass]
public class CoinbaseMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CoinbaseMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	/// <remarks>Use a liquid product with a smaller initial book snapshot.</remarks>
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "SOL-USD",
		BoardCode = BoardCodes.Coinbase,
	};

	[TestMethod]
	public void TickerUsesLastSizeInsteadOfPriceOrDailyVolume()
	{
		var ticker = JsonConvert.DeserializeObject<Ticker>("""{"product_id":"SOL-USD","price":"123.45","last_size":"0.015","volume_24h":"1234.5"}""");
		var message = CoinbaseMessageAdapter.ToLevel1(ticker, DateTime.UtcNow);
		AreEqual(123.45m, message.TryGetDecimal(Level1Fields.LastTradePrice));
		AreEqual(0.015m, message.TryGetDecimal(Level1Fields.LastTradeVolume));
		AreEqual(1234.5m, message.TryGetDecimal(Level1Fields.Volume));
	}

	[TestMethod]
	public void TickerWithoutLastSizeLeavesVolumeUnchanged()
	{
		var ticker = JsonConvert.DeserializeObject<Ticker>("""{"product_id":"SOL-USD","price":"123.45"}""");
		var message = CoinbaseMessageAdapter.ToLevel1(ticker, DateTime.UtcNow);
		IsFalse(message.Changes.ContainsKey(Level1Fields.LastTradeVolume));
	}
}
