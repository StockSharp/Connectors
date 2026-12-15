namespace StockSharp.BitStamp.Native.Model;

class Symbol
{
	[JsonProperty("base_decimals")]
	public int BaseDecimals { get; set; }

	[JsonProperty("minimum_order")]
	public string MinimumOrder { get; set; }

	[JsonProperty("name")]
	public string Name { get; set; }

	[JsonProperty("counter_decimals")]
	public int CounterDecimals { get; set; }

	[JsonProperty("trading")]
	public string Trading { get; set; }

	[JsonProperty("url_symbol")]
	public string UrlSymbol { get; set; }

	[JsonProperty("description")]
	public string Description { get; set; }

	public SecurityMessage ToSecurityMessage(long transactionId)
		=> new()
		{
			SecurityId = Name.ToStockSharp(),
			SecurityType = UrlSymbol == "eurusd" ? SecurityTypes.Currency : SecurityTypes.CryptoCurrency,
			Decimals = CounterDecimals,
			PriceStep = new decimal(1, 0, 0, false, checked((byte)CounterDecimals)),
			VolumeStep = new decimal(1, 0, 0, false, checked((byte)BaseDecimals)),
			// minimum_order is a notional in the quote currency, not a base asset quantity.
			Name = Description,
			OriginalTransactionId = transactionId,
		};
}
