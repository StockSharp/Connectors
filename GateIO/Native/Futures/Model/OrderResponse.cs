namespace StockSharp.GateIO.Native.Futures.Model;

class OrderResponse
{
	[JsonProperty("id")]
	public long Id { get; set; }

	[JsonProperty("user")]
	public long User { get; set; }

	[JsonProperty("contract")]
	public string Contract { get; set; }

	[JsonProperty("create_time")]
	[JsonConverter(typeof(JsonDateTimeConverter))]
	public DateTime CreateTime { get; set; }

	[JsonProperty("size")]
	public decimal? Size { get; set; }

	[JsonProperty("iceberg")]
	public decimal? Iceberg { get; set; }

	[JsonProperty("price")]
	public double? Price { get; set; }

	[JsonProperty("fill_price")]
	public double? FillPrice { get; set; }

	[JsonProperty("left")]
	public decimal? Left { get; set; }

	[JsonProperty("is_liq")]
	public bool IsLiq { get; set; }

	[JsonProperty("is_close")]
	public bool IsClose { get; set; }

	[JsonProperty("refu")]
	public long Refu { get; set; }

	[JsonProperty("status")]
	public string Status { get; set; }

	[JsonProperty("tif")]
	public string Tif { get; set; }

	[JsonProperty("is_reduce_only")]
	public bool IsReduceOnly { get; set; }

	[JsonProperty("text")]
	public string Text { get; set; }
}