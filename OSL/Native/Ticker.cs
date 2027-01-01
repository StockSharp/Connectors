namespace StockSharp.OSL.Native;

sealed record Ticker(string Symbol, decimal? Bid, decimal? Ask, decimal? LastPrice, decimal? BaseVolume,
	decimal? QuoteVolume, decimal? High, decimal? Low);
