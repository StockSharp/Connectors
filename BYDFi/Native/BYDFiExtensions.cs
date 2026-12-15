namespace StockSharp.BYDFi.Native;

static class BYDFiExtensions
{
	private static readonly Dictionary<TimeSpan, string> _intervals = new()
	{
		[TimeSpan.FromMinutes(1)] = "Min1",
		[TimeSpan.FromMinutes(5)] = "Min5",
		[TimeSpan.FromMinutes(15)] = "Min15",
		[TimeSpan.FromMinutes(30)] = "Min30",
		[TimeSpan.FromHours(1)] = "Min60",
		[TimeSpan.FromHours(4)] = "Hour4",
		[TimeSpan.FromHours(8)] = "Hour8",
		[TimeSpan.FromDays(1)] = "Day1",
		[TimeSpan.FromDays(7)] = "Week1",
		[TimeSpan.FromDays(30)] = "Month1",
	};

	public static readonly TimeSpan[] TimeFrames = [.. _intervals.Keys];

	public static string NormalizeSymbol(this string value)
		=> value.ThrowIfEmpty(nameof(value)).Trim().Replace('_', '-').ToUpperInvariant();

	public static string ToContract(this string symbol)
		=> symbol.NormalizeSymbol().Replace('-', '_');

	public static SecurityId ToStockSharp(this string symbol)
		=> new()
		{
			SecurityCode = symbol.NormalizeSymbol(),
			BoardCode = BoardCodes.BYDFi,
		};

	public static decimal? ToDecimal(this string value)
		=> decimal.TryParse(value, NumberStyles.Float,
			CultureInfo.InvariantCulture, out var result)
			? result
			: null;

	public static long? ToLong(this string value)
		=> long.TryParse(value, NumberStyles.Integer,
			CultureInfo.InvariantCulture, out var result)
			? result
			: null;

	public static DateTime ToUtcTime(this long value)
		=> value > 0
			? DateTimeOffset.FromUnixTimeMilliseconds(value).UtcDateTime
			: default;

	public static DateTime? ToUtcTime(this string value)
		=> value.ToLong() is long timestamp && timestamp > 0
			? timestamp.ToUtcTime()
			: null;

	public static decimal PrecisionToStep(this int precision)
	{
		if (precision is < 0 or > 28)
			throw new ArgumentOutOfRangeException(nameof(precision),
				precision, "Precision must be between 0 and 28.");
		var step = 1m;
		for (var i = 0; i < precision; i++)
			step /= 10m;
		return step;
	}

	public static string ToInterval(this TimeSpan timeFrame)
		=> _intervals.TryGetValue(timeFrame, out var value) ? value
			: throw new NotSupportedException($"BYDFi does not support the {timeFrame} candle interval.");

	public static TimeSpan ToTimeFrame(this string interval)
	{
		foreach (var pair in _intervals)
			if (pair.Value == interval)
				return pair.Key;

		throw new InvalidDataException($"BYDFi returned unknown candle interval '{interval}'.");
	}

	public static string ToOrderSide(this int direction) => direction switch
	{
		1 or 2 => "BUY",
		3 or 4 => "SELL",
		_ => throw new InvalidDataException($"BYDFi returned unknown direction '{direction}'."),
	};

	public static Sides ToStockSharpSide(this string value)
		=> value.EqualsIgnoreCase("BUY")
			? Sides.Buy
			: value.EqualsIgnoreCase("SELL")
				? Sides.Sell
				: throw new InvalidDataException(
					$"BYDFi returned unknown side '{value}'.");

	public static BYDFiSides ToNative(this Sides side)
		=> side switch
		{
			Sides.Buy => BYDFiSides.Buy,
			Sides.Sell => BYDFiSides.Sell,
			_ => throw new ArgumentOutOfRangeException(nameof(side), side,
				null),
		};

	public static CurrencyTypes? ToCurrency(this string value)
		=> Enum.TryParse<CurrencyTypes>(value, true, out var currency)
			? currency
			: null;

	public static OrderTypes ToStockSharpOrderType(this string value)
		=> value?.Trim().ToUpperInvariant() switch
		{
			"MARKET" => OrderTypes.Market,
			"STOP" or "TAKE_PROFIT" or "STOP_MARKET" or
				"TAKE_PROFIT_MARKET" or "TRAILING_STOP_MARKET" =>
				OrderTypes.Conditional,
			_ => OrderTypes.Limit,
		};

	public static OrderStates ToStockSharpOrderState(this string value)
		=> value?.Trim().ToUpperInvariant() switch
		{
			"NEW" or "PARTIALLY_FILLED" or "PENDING" =>
				OrderStates.Active,
			"FILLED" or "CANCELED" or "CANCELLED" or "EXPIRED" =>
				OrderStates.Done,
			"REJECTED" => OrderStates.Failed,
			_ => OrderStates.None,
		};

	public static TimeInForce? ToStockSharpTimeInForce(this string value)
		=> value?.Trim().ToUpperInvariant() switch
		{
			"GTC" or "POST_ONLY" => TimeInForce.PutInQueue,
			"IOC" => TimeInForce.CancelBalance,
			"FOK" => TimeInForce.MatchOrCancel,
			_ => null,
		};

	public static BYDFiTimeInForce ToNative(this TimeInForce? value,
		bool isPostOnly)
		=> isPostOnly
			? BYDFiTimeInForce.PostOnly
			: value switch
			{
				null or TimeInForce.PutInQueue =>
					BYDFiTimeInForce.GoodTillCanceled,
				TimeInForce.CancelBalance =>
					BYDFiTimeInForce.ImmediateOrCancel,
				TimeInForce.MatchOrCancel => BYDFiTimeInForce.FillOrKill,
				_ => throw new ArgumentOutOfRangeException(nameof(value),
					value, null),
			};
}
