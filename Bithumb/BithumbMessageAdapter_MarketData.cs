namespace StockSharp.Bithumb;

public partial class BithumbMessageAdapter
{
	private readonly HashSet<SecurityId> _orderBookSubscriptions = [];
	private readonly Dictionary<SecurityId, long> _tradesSubscriptions = [];
	private readonly HashSet<SecurityId> _level1Subscriptions = [];

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg,
		CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var secTypes = lookupMsg.GetSecurityTypes();
		var left = lookupMsg.Count ?? long.MaxValue;

		foreach (var symbol in await _httpClient.GetSymbolsAsync(cancellationToken))
		{
			var secMsg = new SecurityMessage
			{
				SecurityId = symbol.Market.ToStockSharp(),
				Name = symbol.EnglishName,
				OriginalTransactionId = lookupMsg.TransactionId,
			}.FillDefaultCryptoFields();

			if (!secMsg.IsMatch(lookupMsg, secTypes))
				continue;

			await SendOutMessageAsync(secMsg, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	private static readonly Dictionary<TimeSpan, string> _candlePaths = new()
	{
		[TimeSpan.FromMinutes(1)] = "minutes/1",
		[TimeSpan.FromMinutes(3)] = "minutes/3",
		[TimeSpan.FromMinutes(5)] = "minutes/5",
		[TimeSpan.FromMinutes(10)] = "minutes/10",
		[TimeSpan.FromMinutes(15)] = "minutes/15",
		[TimeSpan.FromMinutes(30)] = "minutes/30",
		[TimeSpan.FromHours(1)] = "minutes/60",
		[TimeSpan.FromHours(4)] = "minutes/240",
		[TimeSpan.FromDays(1)] = "days",
	};

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (!mdMsg.IsSubscribe)
			return;

		if (!_candlePaths.TryGetValue(mdMsg.GetTimeFrame(), out var path))
			throw new NotSupportedException(mdMsg.DataType2.ToString());

		var symbol = mdMsg.SecurityId.ToSymbol();
		var snapshotTime = CurrentTime;
		var to = mdMsg.To is { } end && end < snapshotTime ? end : snapshotTime;

		Task<Ohlc[]> Load(DateTime before, int count)
			=> _httpClient.GetCandlesAsync(symbol, path, before, count, cancellationToken);

		var candles = await LoadCandlesAsync(mdMsg.From, to, mdMsg.Count, Load, cancellationToken);

		foreach (var candle in candles)
			await SendOutMessageAsync(candle.ToCandleMessage(mdMsg, snapshotTime), cancellationToken);

		await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
	}

	internal static async Task<List<Ohlc>> LoadCandlesAsync(DateTime? from, DateTime to, long? count,
		Func<DateTime, int, Task<Ohlc[]>> load, CancellationToken cancellationToken)
	{
		const int maxPage = 200;
		var left = count ?? (from is null ? maxPage : long.MaxValue);
		var candles = new List<Ohlc>();

		// Bithumb pages backwards from an exclusive second. StockSharp includes the upper bound.
		var before = to.AddSeconds(1);

		while (left > 0 && (from == null || before > from))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var limit = (int)Math.Min(left, maxPage);
			var page = await load(before, limit);
			var previous = before;

			foreach (var candle in page.OrderByDescending(c => c.Time))
			{
				if (candle.Time >= before || candle.Time > to)
					continue;

				if (candle.Time < from)
				{
					left = 0;
					break;
				}

				candles.Add(candle);
				before = candle.Time;

				if (--left == 0)
					break;
			}

			if (page.Length < limit || before == previous)
				break;
		}

		candles.Reverse();
		return candles;
	}

	private ValueTask ProcessTickerAsync(Ticker ticker, CancellationToken cancellationToken)
	{
		var serverTime = ticker.Timestamp == default ? CurrentTime : ticker.Timestamp;

		return SendOutMessageAsync(new Level1ChangeMessage
		{
			ServerTime = serverTime,
			SecurityId = ticker.Symbol.ToStockSharp(),
		}
		.TryAdd(Level1Fields.OpenPrice, ticker.OpeningPrice)
		.TryAdd(Level1Fields.HighPrice, ticker.HighPrice)
		.TryAdd(Level1Fields.LowPrice, ticker.LowPrice)
		.TryAdd(Level1Fields.LastTradePrice, ticker.TradePrice)
		.TryAdd(Level1Fields.LastTradeVolume, ticker.TradeVolume)
		.TryAdd(Level1Fields.LastTradeTime, ticker.TradeTimestamp)
		.TryAdd(Level1Fields.LastTradeOrigin, ticker.AskBid.ToOriginSide())
		.TryAdd(Level1Fields.Change, ticker.ChangePrice)
		.TryAdd(Level1Fields.Volume, ticker.AccumulatedVolume24H), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg,
		CancellationToken cancellationToken)
	{
		var symbol = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			_level1Subscriptions.Add(mdMsg.SecurityId);
			await _pusherClient.SubscribeTickerAsync(mdMsg.TransactionId, symbol, cancellationToken);
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_level1Subscriptions.Remove(mdMsg.SecurityId);
			await _pusherClient.UnsubscribeTickerAsync(mdMsg.TransactionId, symbol, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg,
		CancellationToken cancellationToken)
	{
		var symbol = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			_orderBookSubscriptions.Add(mdMsg.SecurityId);
			await _pusherClient.SubscribeOrderBookAsync(mdMsg.TransactionId, symbol, cancellationToken);
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_orderBookSubscriptions.Remove(mdMsg.SecurityId);
			await _pusherClient.UnsubscribeOrderBookAsync(mdMsg.TransactionId, symbol, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg,
		CancellationToken cancellationToken)
	{
		var symbol = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is DateTime from)
			{
				var to = mdMsg.To ?? DateTime.UtcNow;
				var trades = await _httpClient.GetTransactionsAsync(symbol, cancellationToken);

				foreach (var trade in trades.OrderBy(t => t.Time))
				{
					if (trade.Time < from || trade.Time > to)
						continue;

					await ProcessTickAsync(mdMsg.TransactionId, trade, cancellationToken);
				}
			}

			if (!mdMsg.IsHistoryOnly())
			{
				_tradesSubscriptions[mdMsg.SecurityId] = mdMsg.TransactionId;
				await _pusherClient.SubscribeTransactionAsync(mdMsg.TransactionId, symbol,
					cancellationToken);
			}

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_tradesSubscriptions.Remove(mdMsg.SecurityId);
			await _pusherClient.UnsubscribeTransactionAsync(mdMsg.TransactionId, symbol,
				cancellationToken);
		}
	}

	private ValueTask ProcessTickAsync(long originTransId, Transaction trade,
		CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = trade.Symbol.ToStockSharp(),
			TradeId = trade.Id,
			TradePrice = trade.Price,
			TradeVolume = trade.Amount,
			ServerTime = trade.Time,
			OriginalTransactionId = originTransId,
			OriginSide = trade.Side.ToOriginSide(),
		}, cancellationToken);
	}

	private ValueTask SessionOnTickerChanged(Ticker ticker,
		CancellationToken cancellationToken)
	{
		var securityId = ticker.Symbol.ToStockSharp();

		return _level1Subscriptions.Contains(securityId)
			? ProcessTickerAsync(ticker, cancellationToken)
			: default;
	}

	private ValueTask SessionOnNewTrade(Transaction trade,
		CancellationToken cancellationToken)
	{
		var securityId = trade.Symbol.ToStockSharp();

		return _tradesSubscriptions.TryGetValue(securityId, out var transactionId)
			? ProcessTickAsync(transactionId, trade, cancellationToken)
			: default;
	}

	private ValueTask SessionOnOrderBookChanged(OrderBook book,
		CancellationToken cancellationToken)
	{
		var securityId = book.Symbol.ToStockSharp();

		if (!_orderBookSubscriptions.Contains(securityId))
			return default;

		return SendOutMessageAsync(new QuoteChangeMessage
		{
			SecurityId = securityId,
			Bids = [.. book.Units.Select(unit => new QuoteChange(unit.BidPrice, unit.BidSize))],
			Asks = [.. book.Units.Select(unit => new QuoteChange(unit.AskPrice, unit.AskSize))],
			ServerTime = book.Timestamp,
		}, cancellationToken);
	}
}
