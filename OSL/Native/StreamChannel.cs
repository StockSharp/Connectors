namespace StockSharp.OSL.Native;

readonly record struct StreamChannel(string Name, string Symbol)
{
	public const string Ticker = "ticker";
	public const string Trades = "trade";
	public const string Books5 = "books5";
	public const string Books15 = "books15";
	public const string Orders = "orders";
	public const string Fills = "fill";
	public const string Assets = "spotAssets";

	private string Selector => Name == Assets ? "coin" : "instId";

	public static StreamChannel Parse(JObject arg)
	{
		var name = (string)arg["channel"];
		return new(name, (string)arg[name == Assets ? "coin" : "instId"]);
	}

	public static string Command(StreamChannel[] channels, bool subscribe)
		=> JsonConvert.SerializeObject(new
		{
			op = subscribe ? "subscribe" : "unsubscribe",
			args = channels.Select(c => new JObject
			{
				["instType"] = "SPOT",
				["channel"] = c.Name,
				[c.Selector] = c.Symbol,
			}),
		});
}
