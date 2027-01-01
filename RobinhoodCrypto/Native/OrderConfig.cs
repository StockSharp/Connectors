namespace StockSharp.RobinhoodCrypto.Native;

sealed record OrderConfig(decimal? AssetQuantity, decimal? LimitPrice, decimal? StopPrice, string TimeInForce);
