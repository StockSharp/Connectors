namespace StockSharp.RobinhoodCrypto;

static class RobinhoodCryptoDisplay
{
	/// <summary>Product name used to distinguish crypto accounts from Robinhood agent accounts.</summary>
	public static string Name => "Robinhood Crypto";

	/// <summary>Localized description of the crypto connection.</summary>
	public static string Description => LocalizedStrings.CryptoConnector;

	/// <summary>Localized market group.</summary>
	public static string GroupName => LocalizedStrings.Cryptocurrency;
}
