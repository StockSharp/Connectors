namespace StockSharp.Bithumb.Native.Model;

sealed class OrderBookEntry
{
	[JsonProperty("ask_price")]
	public decimal AskPrice { get; set; }

	[JsonProperty("bid_price")]
	public decimal BidPrice { get; set; }

	[JsonProperty("ask_size")]
	public decimal AskSize { get; set; }

	[JsonProperty("bid_size")]
	public decimal BidSize { get; set; }
}

sealed class OrderBook
{
	[JsonProperty("market")]
	public string Market { get; set; }

	[JsonProperty("code")]
	public string Code { get; set; }

	[JsonProperty("timestamp")]
	private long UnixTimestamp { get; set; }

	// The order book feed uses microseconds, while REST and older snapshots use milliseconds.
	[JsonIgnore]
	public DateTime Timestamp => UnixTimestamp >= 1_000_000_000_000_000L
		? DateTime.UnixEpoch.AddTicks(checked(UnixTimestamp * 10))
		: DateTimeOffset.FromUnixTimeMilliseconds(UnixTimestamp).UtcDateTime;

	[JsonProperty("orderbook_units")]
	public OrderBookEntry[] Units { get; set; }

	[JsonIgnore]
	public string Symbol => Code.IsEmpty() ? Market : Code;
}
