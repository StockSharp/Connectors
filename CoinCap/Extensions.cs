namespace StockSharp.CoinCap;

static class Extensions
{
	public static readonly PairSet<TimeSpan, string> TimeFrames = new()
	{
		{ TimeSpan.FromMinutes(1), "m1" },
		{ TimeSpan.FromMinutes(5), "m5" },
		{ TimeSpan.FromMinutes(15), "m15" },
		{ TimeSpan.FromMinutes(30), "m30" },
		{ TimeSpan.FromHours(1), "h1" },
		{ TimeSpan.FromHours(2), "h2" },
		{ TimeSpan.FromHours(6), "h6" },
		{ TimeSpan.FromHours(12), "h12" },
		{ TimeSpan.FromDays(1), "d1" },
	};
}
