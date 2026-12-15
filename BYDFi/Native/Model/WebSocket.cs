namespace StockSharp.BYDFi.Native.Model;

readonly record struct BYDFiStream(string Symbol, string Channel, string Interval = null, int? Limit = null)
{
	public object Request(bool subscribe)
		=> new
		{
			method = (subscribe ? "sub." : "unsub.") + Channel,
			param = new { symbol = Symbol.ToContract(), interval = Interval, limit = Limit },
		};
}

sealed class BYDFiWsEnvelope
{
	public string Channel { get; init; }
	public string Symbol { get; init; }
	public long Ts { get; init; }
	public Newtonsoft.Json.Linq.JToken Data { get; init; }
}
