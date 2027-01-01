namespace StockSharp.SwissquoteFix;

using StockSharp.Localization;

static class SwissquoteFixDisplay
{
	/// <summary>Product name used to distinguish this session from Swissquote OpenWealth.</summary>
	public static string Name => "Swissquote FX/CFD FIX";

	/// <summary>Localized description of the FIX connection.</summary>
	public static string Description => LocalizedStrings.FixConnector;

	/// <summary>Localized market group.</summary>
	public static string GroupName => LocalizedStrings.Forex;
}
