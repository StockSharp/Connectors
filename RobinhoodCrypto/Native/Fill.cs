namespace StockSharp.RobinhoodCrypto.Native;

sealed record Fill(decimal EffectivePrice, decimal Quantity, DateTime Timestamp);
