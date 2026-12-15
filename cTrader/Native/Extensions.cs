namespace StockSharp.cTrader.Native;

static class Extensions
{
	public static ProtoOAOrderType ToNative(this OrderTypes? orderType, cTraderOrderCondition condition)
	{
		ProtoOAOrderType toNative()
		{
			if (condition is null)
				return ProtoOAOrderType.Limit;

			if (condition.StopLoss is not null && condition.TakeProfit is not null)
				return ProtoOAOrderType.StopLossTakeProfit;
			else if (condition.Price is null)
				return ProtoOAOrderType.Stop;
			else
				return ProtoOAOrderType.StopLimit;
		}

		return orderType switch
		{
			null or OrderTypes.Limit => ProtoOAOrderType.Limit,
			OrderTypes.Market => ProtoOAOrderType.Market,
			OrderTypes.Conditional => toNative(),
			_ => throw new ArgumentOutOfRangeException(nameof(orderType), orderType, LocalizedStrings.InvalidValue),
		};
	}

	public static OrderTypes FromNative(this ProtoOAOrderType type)
		=> type switch
		{
			ProtoOAOrderType.Limit => OrderTypes.Limit,
			ProtoOAOrderType.Market => OrderTypes.Market,
			_ => OrderTypes.Conditional,
		};

	public static ProtoOATimeInForce ToNative(this TimeInForce tif)
		=> tif switch
		{
			TimeInForce.PutInQueue => ProtoOATimeInForce.GoodTillCancel,
			TimeInForce.MatchOrCancel => ProtoOATimeInForce.FillOrKill,
			TimeInForce.CancelBalance => ProtoOATimeInForce.ImmediateOrCancel,
			_ => throw new ArgumentOutOfRangeException(nameof(tif), tif, LocalizedStrings.InvalidValue),
		};

	public static TimeInForce FromNative(this ProtoOATimeInForce tif)
		=> tif switch
		{
			ProtoOATimeInForce.GoodTillCancel => TimeInForce.PutInQueue,
			ProtoOATimeInForce.FillOrKill => TimeInForce.MatchOrCancel,
			ProtoOATimeInForce.ImmediateOrCancel => TimeInForce.CancelBalance,
			_ => throw new ArgumentOutOfRangeException(nameof(tif), tif, LocalizedStrings.InvalidValue),
		};

	public static ProtoOATradeSide ToNative(this Sides side)
		=> side switch
		{
			Sides.Buy => ProtoOATradeSide.Buy,
			Sides.Sell => ProtoOATradeSide.Sell,
			_ => throw new ArgumentOutOfRangeException(nameof(side), side, LocalizedStrings.InvalidValue),
		};

	public static Sides FromNative(this ProtoOATradeSide side)
		=> side switch
		{
			ProtoOATradeSide.Buy => Sides.Buy,
			ProtoOATradeSide.Sell => Sides.Sell,
			_ => throw new ArgumentOutOfRangeException(nameof(side), side, LocalizedStrings.InvalidValue),
		};

	public static OrderStates FromNative(this ProtoOAOrderStatus status)
		=> status switch
		{
			ProtoOAOrderStatus.OrderStatusAccepted => OrderStates.Active,

			ProtoOAOrderStatus.OrderStatusFilled or ProtoOAOrderStatus.OrderStatusExpired or
			ProtoOAOrderStatus.OrderStatusCancelled => OrderStates.Done,

			ProtoOAOrderStatus.OrderStatusRejected => OrderStates.Failed,

			_ => throw new ArgumentOutOfRangeException(nameof(status), status, LocalizedStrings.InvalidValue),
		};

	public static OrderStates? FromNative(this ProtoOADealStatus status)
		=> status switch
		{
			ProtoOADealStatus.Filled => OrderStates.Done,
			ProtoOADealStatus.PartiallyFilled => OrderStates.Active,
			ProtoOADealStatus.Error or ProtoOADealStatus.Rejected or ProtoOADealStatus.InternallyRejected => OrderStates.Failed,
			ProtoOADealStatus.Missed => null,

			_ => throw new ArgumentOutOfRangeException(nameof(status), status, LocalizedStrings.InvalidValue),
		};

	public static long? TryToAccountId(this string portfolioName)
		=> long.TryParse(portfolioName, out var accId) ? accId : null;

	public static long ToAccountId(this string portfolioName)
		=> portfolioName.To<long>();

	public static string ToPortfolioName(this long accountId)
		=> accountId.To<string>();

	public static string ToPortfolioName(this ulong accountId)
		=> accountId.To<string>();

	public static readonly PairSet<TimeSpan, ProtoOATrendbarPeriod> TimeFrames = new()
	{
		{ TimeSpan.FromMinutes(1), ProtoOATrendbarPeriod.M1 },
		{ TimeSpan.FromMinutes(2), ProtoOATrendbarPeriod.M2 },
		{ TimeSpan.FromMinutes(3), ProtoOATrendbarPeriod.M3 },
		{ TimeSpan.FromMinutes(4), ProtoOATrendbarPeriod.M4 },
		{ TimeSpan.FromMinutes(5), ProtoOATrendbarPeriod.M5 },
		{ TimeSpan.FromMinutes(10), ProtoOATrendbarPeriod.M10 },
		{ TimeSpan.FromMinutes(15), ProtoOATrendbarPeriod.M15 },
		{ TimeSpan.FromMinutes(30), ProtoOATrendbarPeriod.M30 },
		{ TimeSpan.FromHours(1), ProtoOATrendbarPeriod.H1 },
		{ TimeSpan.FromHours(4), ProtoOATrendbarPeriod.H4 },
		{ TimeSpan.FromHours(12), ProtoOATrendbarPeriod.H12 },
		{ TimeSpan.FromDays(1), ProtoOATrendbarPeriod.D1 },
		{ TimeSpan.FromDays(7), ProtoOATrendbarPeriod.W1 },
		{ TimeSpan.FromDays(30), ProtoOATrendbarPeriod.Mn1 },
	};

	public static ProtoOATrendbarPeriod ToNative(this TimeSpan timeFrame)
	{
		if (!TimeFrames.TryGetValue(timeFrame, out var period))
			throw new ArgumentOutOfRangeException(nameof(timeFrame), timeFrame, LocalizedStrings.InvalidValue);

		return period;
	}

	public static TimeSpan FromNative(this ProtoOATrendbarPeriod period)
	{
		if (!TimeFrames.TryGetKey(period, out var timeFrame))
			throw new ArgumentOutOfRangeException(nameof(period), period, LocalizedStrings.InvalidValue);

		return timeFrame;
	}

	public static decimal FromVolume(this long volume) => volume / 100m;
	public static decimal FromVolume(this ulong volume) => volume / 100m;

	public static decimal FromMoney(decimal value, uint? digits)
		=> value * checked((int)(digits ?? 2)).GetPriceStep();

	public static long ToOrderVolume(this decimal amount)
	{
		if (amount <= 0 || amount > long.MaxValue / 100m || amount % 0.01m != 0)
			throw new ArgumentOutOfRangeException(nameof(amount), amount, "Order volume must be a positive whole number of hundredths.");

		return (long)(amount * 100m);
	}

	public static decimal FromRelativePrice(this long price) => price / 100_000m;
	public static decimal FromRelativePrice(this ulong price) => price / 100_000m;

	public static SecurityMessage ToSecurity(this ProtoOASymbol symbol, long transId, string name, string description)
		=> new()
		{
			SecurityId = new()
			{
				SecurityCode = name,
				BoardCode = BoardCodes.cTrader,
				NativeAsInt = symbol.SymbolId,
			},
			Name = description,
			OriginalTransactionId = transId,
			Multiplier = symbol.HasLotSize ? symbol.LotSize.FromVolume() : null,
			MaxVolume = symbol.HasMaxVolume ? symbol.MaxVolume.FromVolume() : null,
			MinVolume = symbol.HasMinVolume ? symbol.MinVolume.FromVolume() : null,
			PriceStep = symbol.HasDigits ? symbol.Digits.GetPriceStep() : null,
			VolumeStep = symbol.HasStepVolume ? symbol.StepVolume.FromVolume() : null,
			Decimals = symbol.HasDigits ? symbol.Digits : null,
			Shortable = symbol.HasEnableShortSelling ? symbol.EnableShortSelling : null,
		};

	public static QuoteChangeMessage ToOrderBook(this ProtoOADepthEvent msg, Dictionary<ulong, (Sides side, ulong price)> quotes, bool snapshot)
	{
		var bids = new List<QuoteChange>();
		var asks = new List<QuoteChange>();

		var prices = new HashSet<(Sides side, ulong price)>();

		foreach (var quote in msg.NewQuotes)
		{
			if (quote.HasBid)
			{
				prices.Add((Sides.Buy, quote.Bid));

				var qc = new QuoteChange(quote.Bid.FromRelativePrice(), quote.Size.FromVolume());

				if (quote.HasId)
					quotes[quote.Id] = (Sides.Buy, quote.Bid);

				bids.Add(qc);
			}
			else if (quote.HasAsk)
			{
				prices.Add((Sides.Sell, quote.Ask));

				var qc = new QuoteChange(quote.Ask.FromRelativePrice(), quote.Size.FromVolume());

				if (quote.HasId)
					quotes[quote.Id] = (Sides.Sell, quote.Ask);

				asks.Add(qc);
			}
		}

		foreach (var q in msg.DeletedQuotes)
		{
			if (quotes.TryGetAndRemove(q, out var quote))
			{
				var price = quote.price;

				if (prices.Contains(quote))
					continue;

				if (quote.side == Sides.Buy)
					bids.Add(new(price.FromRelativePrice(), 0));
				else
					asks.Add(new(price.FromRelativePrice(), 0));
			}
		}

		return new()
		{
			SecurityId = new() { NativeAsInt = (long)msg.SymbolId },
			State = snapshot ? QuoteChangeStates.SnapshotComplete : QuoteChangeStates.Increment,
			ServerTime = DateTime.UtcNow,
			Bids = bids.OrderByDescending(q => q.Price).ToArray(),
			Asks = asks.OrderBy(q => q.Price).ToArray(),
		};
	}

	public static Level1ChangeMessage ToLevel1(this ProtoOASpotEvent msg)
		=> new Level1ChangeMessage
		{
			SecurityId = new() { NativeAsInt = msg.SymbolId },
			ServerTime = msg.HasTimestamp ? msg.Timestamp.FromUnix(false) : DateTime.UtcNow,
		}
		.TryAdd(Level1Fields.BestBidPrice, msg.HasBid ? msg.Bid.FromRelativePrice() : (decimal?)null)
		.TryAdd(Level1Fields.BestAskPrice, msg.HasAsk ? msg.Ask.FromRelativePrice() : (decimal?)null)
		.TryAdd(Level1Fields.ClosePrice, msg.HasSessionClose ? msg.SessionClose.FromRelativePrice() : (decimal?)null);

	public static TimeFrameCandleMessage ToCandle(this ProtoOATrendbar bar, long transId, CandleStates state)
		=> new()
		{
			OpenTime = DateTime.UnixEpoch.AddMinutes(bar.UtcTimestampInMinutes),
			TotalVolume = bar.Volume,
			TotalTicks = bar.Volume is >= 0 and <= int.MaxValue ? (int)bar.Volume : null,
			OpenPrice = (bar.Low + (long)bar.DeltaOpen).FromRelativePrice(),
			HighPrice = (bar.Low + (long)bar.DeltaHigh).FromRelativePrice(),
			LowPrice = bar.Low.FromRelativePrice(),
			ClosePrice = (bar.Low + (long)bar.DeltaClose).FromRelativePrice(),
			OriginalTransactionId = transId,
			State = state,
		};

	public static ExecutionMessage ToExecution(this ProtoOADeal deal, long transId)
		=> new()
		{
			DataTypeEx = DataType.Transactions,
			OriginalTransactionId = transId,
			SecurityId = new() { NativeAsInt = deal.SymbolId },
			ServerTime = deal.HasCreateTimestamp ? deal.CreateTimestamp.FromUnix(false) : deal.UtcLastUpdateTimestamp.FromUnix(false),
			HasOrderInfo = true,
			OrderId = deal.OrderId.DefaultAsNull(),
			OrderState = deal.HasDealStatus ? deal.DealStatus.FromNative() : null,
			Balance = deal.HasVolume && deal.HasFilledVolume ? (deal.Volume - deal.FilledVolume).FromVolume() : null,
			TradeId = deal.DealId.DefaultAsNull(),
			Commission = deal.HasCommission ? FromMoney(deal.Commission, deal.HasMoneyDigits ? deal.MoneyDigits : null) : null,
			TradePrice = deal.HasExecutionPrice ? (decimal)deal.ExecutionPrice : null,
			TradeVolume = deal.HasFilledVolume ? deal.FilledVolume.FromVolume() : null,
		};

	public static long GetPosSize(this ProtoOAPosition pos)
	{
		if (pos is null)
			throw new ArgumentNullException(nameof(pos));

		return (pos.TradeData.TradeSide == ProtoOATradeSide.Buy ? 1 : -1) * pos.TradeData.Volume;
	}
}