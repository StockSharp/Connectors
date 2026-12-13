namespace StockSharp.Polymarket.Native.Model;

sealed class PolymarketPagination
{
	/// <summary>Whether the requested time range has another page.</summary>
	[JsonProperty("has_more")]
	public bool HasMore { get; init; }

	/// <summary>Opaque cursor for the next page of the same request.</summary>
	[JsonProperty("next_cursor")]
	public string NextCursor { get; init; }
}
