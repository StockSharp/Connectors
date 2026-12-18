namespace StockSharp.Bittrex.Native.Model;

class MarketSummary
{
	public string MarketName { get; set; }
	public decimal? High { get; set; }
	public decimal? Low { get; set; }
	public decimal? Volume { get; set; }
	public decimal? Last { get; set; }
	public decimal? BaseVolume { get; set; }
	public DateTime Timestamp { get; set; }
	public decimal? Bid { get; set; }
	public decimal? Ask { get; set; }
	public int? OpenBuyOrders { get; set; }
	public int? OpenSellOrders { get; set; }
	public decimal? PrevDay { get; set; }
	public DateTime Created { get; set; }
	public string DisplayMarketName { get; set; }
}

class WsTicker
{
	[JsonProperty("M")]
	public string Market { get; set; }

	[JsonProperty("H")]
	public decimal? High { get; set; }

	[JsonProperty("L")]
	public decimal? Low { get; set; }

	[JsonProperty("V")]
	public decimal? Volume { get; set; }

	[JsonProperty("l")]
	public decimal? Last { get; set; }

	[JsonProperty("m")]
	public decimal? BaseVolume { get; set; }

	[JsonProperty("T")]
	[JsonConverter(typeof(JsonDateTimeMlsConverter))]
	public DateTime TimeStamp { get; set; }

	[JsonProperty("B")]
	public decimal? Bid { get; set; }

	[JsonProperty("A")]
	public decimal? Ask { get; set; }

	[JsonProperty("G")]
	public int OpenBuyOrders { get; set; }

	[JsonProperty("g")]
	public int OpenSellOrders { get; set; }

	[JsonProperty("PD")]
	public decimal? PrevDay { get; set; }
}

class WsMarketSummary
{
	[JsonProperty("N")]
	public long Nonce { get; set; }

	[JsonProperty("D")]
	public IEnumerable<WsTicker> Tickers { get; set; }
}