namespace StockSharp.RobinhoodCrypto.Native;

sealed record Holding(string AccountNumber, string AssetCode, decimal TotalQuantity, decimal QuantityAvailableForTrading);
