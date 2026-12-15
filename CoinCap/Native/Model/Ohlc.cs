namespace StockSharp.CoinCap.Native.Model;

class Ohlc
{
	[JsonProperty("open")]
	public decimal? Open { get; set; }

	[JsonProperty("high")]
	public decimal? High { get; set; }

	[JsonProperty("low")]
	public decimal? Low { get; set; }

	[JsonProperty("close")]
	public decimal? Close { get; set; }

	[JsonProperty("volume")]
	public decimal? Volume { get; set; }

	[JsonProperty("period")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	public DateTime Period { get; set; }

	[JsonProperty("timestamp")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	private DateTime Timestamp { set => Period = value; }

	[JsonProperty("time")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	private DateTime Time { set => Period = value; }
}