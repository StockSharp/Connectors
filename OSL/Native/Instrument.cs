namespace StockSharp.OSL.Native;

sealed record Instrument(string Symbol, string BaseAsset, string QuoteAsset, SymbolStatuses Status,
	[property: JsonProperty("retailAvailable")] bool IsRetailAvailable,
	[property: JsonProperty("piAvailable")] bool IsPiAvailable, decimal? TickSize, decimal? StepSize, decimal? MinQuantity, decimal? LimitMaxQuantity);
