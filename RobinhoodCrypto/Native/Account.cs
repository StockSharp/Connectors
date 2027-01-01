namespace StockSharp.RobinhoodCrypto.Native;

sealed record Account(string AccountNumber, string Status, bool IsApiTradable, decimal? BuyingPower, string BuyingPowerCurrency);
