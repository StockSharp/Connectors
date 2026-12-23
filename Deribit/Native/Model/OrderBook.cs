namespace StockSharp.Deribit.Native.Model;

[JsonConverter(typeof(JArrayToObjectConverter))]
class OrderBookEntry
{
	public string Command { get; set; }
	public decimal Price { get; set; }
	public decimal Quantity { get; set; }
}

class OrderBook
{
	[JsonProperty("type")]
	public string Type { get; set; }

	[JsonProperty("instrument_name")]
	public string Instrument { get; set; }

	[JsonProperty("bids")]
	public OrderBookEntry[] Bids { get; set; }

	[JsonProperty("asks")]
	public OrderBookEntry[] Asks { get; set; }

	[JsonProperty("timestamp")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	public DateTime Timestamp { get; set; }

	[JsonProperty("change_id")]
	public long ChangeId { get; set; }
}
