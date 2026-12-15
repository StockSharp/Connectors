namespace StockSharp.BitStamp.Native.Model;

using Newtonsoft.Json.Linq;

class UserTransaction
{
	[JsonProperty("datetime")]
	public DateTime Time { get; set; }

	[JsonProperty("id")]
	public long Id { get; set; }

	[JsonProperty("type")]
	public int Type { get; set; }

	[JsonProperty("fee")]
	public decimal Fee { get; set; }

	[JsonProperty("order_id")]
	public long OrderId { get; set; }

	[JsonExtensionData]
	private IDictionary<string, JToken> _fields = new Dictionary<string, JToken>(StringComparer.OrdinalIgnoreCase);

	public (SecurityId security, decimal price, decimal volume) GetTrade()
	{
		// The exchange names the amount and rate fields after the currencies.
		foreach (var (name, value) in _fields)
		{
			var separator = name.IndexOf('_');

			if (separator <= 0 || name.LastIndexOf('_') != separator || value.Type == JTokenType.Null)
				continue;

			var asset = name[..separator];
			var quote = name[(separator + 1)..];

			if (!_fields.TryGetValue(asset, out var amount) || amount.Type == JTokenType.Null ||
				!asset.All(char.IsAsciiLetterOrDigit) || quote.Length == 0 || !quote.All(char.IsAsciiLetterOrDigit))
				continue;

			if ((decimal)value > 0 && (decimal)amount != 0)
				return ($"{asset}/{quote}".ToStockSharp(), (decimal)value, ((decimal)amount).Abs());
		}

		throw new InvalidOperationException($"Bitstamp transaction {Id} has no market and base amount.");
	}
}
