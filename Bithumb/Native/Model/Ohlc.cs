namespace StockSharp.Bithumb.Native.Model;

class Ohlc
{
	[JsonProperty("candle_date_time_utc", Required = Required.Always)]
	public DateTime Time { get; set; }

	[JsonProperty("opening_price")]
	public decimal Open { get; set; }

	[JsonProperty("high_price")]
	public decimal High { get; set; }

	[JsonProperty("low_price")]
	public decimal Low { get; set; }

	[JsonProperty("trade_price")]
	public decimal Close { get; set; }

	[JsonProperty("candle_acc_trade_volume")]
	public decimal Volume { get; set; }

	public TimeFrameCandleMessage ToCandleMessage(MarketDataMessage subscription, DateTime snapshotTime)
	{
		var duration = subscription.GetTimeFrame();
		var openTime = Time.UtcKind();

		return new()
		{
			SecurityId = subscription.SecurityId,
			OriginalTransactionId = subscription.TransactionId,
			TypedArg = duration,
			OpenTime = openTime,
			OpenPrice = Open,
			HighPrice = High,
			LowPrice = Low,
			ClosePrice = Close,
			TotalVolume = Volume,
			State = openTime + duration <= snapshotTime ? CandleStates.Finished : CandleStates.Active,
		};
	}
}
