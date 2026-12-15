namespace StockSharp.BitStamp.Native.Model;

class Ticker
{
	[JsonProperty("timestamp")]
	[JsonConverter(typeof(JsonDateTimeConverter))]
	public DateTime Time { get; set; }

	[JsonProperty("market")]
	public string Market { get; set; }

	[JsonProperty("last")]
	public decimal? Last { get; set; }

	[JsonProperty("bid")]
	public decimal? Bid { get; set; }

	[JsonProperty("ask")]
	public decimal? Ask { get; set; }

	[JsonProperty("open")]
	public decimal? Open { get; set; }

	[JsonProperty("high")]
	public decimal? High { get; set; }

	[JsonProperty("low")]
	public decimal? Low { get; set; }

	[JsonProperty("volume")]
	public decimal? Volume { get; set; }

	public Level1ChangeMessage ToLevel1(SecurityId securityId, long transactionId)
		=> new Level1ChangeMessage
		{
			SecurityId = securityId,
			OriginalTransactionId = transactionId,
			ServerTime = Time,
		}
		.TryAdd(Level1Fields.LastTradePrice, Last)
		.TryAdd(Level1Fields.BestBidPrice, Bid)
		.TryAdd(Level1Fields.BestAskPrice, Ask)
		.TryAdd(Level1Fields.OpenPrice, Open)
		.TryAdd(Level1Fields.HighPrice, High)
		.TryAdd(Level1Fields.LowPrice, Low)
		.TryAdd(Level1Fields.Volume, Volume);
}
