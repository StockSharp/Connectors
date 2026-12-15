namespace StockSharp.GateIO.Native.Futures.Model;

class Trade
{
	[JsonProperty("id")]
	public long Id { get; set; }

	[JsonProperty("create_time_ms")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	public DateTime CreateTime { get; set; }

	[JsonProperty("contract")]
	public string Contract { get; set; }

	[JsonProperty("size")]
	public decimal? Size { get; set; }

	[JsonProperty("price")]
	public double? Price { get; set; }

	[JsonProperty("is_maker")]
	public bool? IsMaker { get; set; }
}