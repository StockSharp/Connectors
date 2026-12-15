namespace StockSharp.CoinCap.Native.Model;

class Asset
{
	[JsonProperty("id")]
	public string Id { get; set; }

	[JsonProperty("slug")]
	public string Slug
	{
		get => field ?? Id;
		set;
	}

	[JsonProperty("symbol")]
	public string Symbol { get; set; }

	[JsonProperty("name")]
	public string Name { get; set; }
}
