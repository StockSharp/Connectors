namespace StockSharp.RobinhoodCrypto.Native;

sealed record TradingPair(string Symbol, string AssetCode, string QuoteCode, bool IsApiTradable,
	decimal? AssetIncrement, decimal? QuoteIncrement, decimal? MaxOrderSize, decimal? MinOrderAmount);
