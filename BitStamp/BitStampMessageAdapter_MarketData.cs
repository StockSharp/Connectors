namespace StockSharp.BitStamp;

partial class BitStampMessageAdapter
{
	private readonly SynchronizedDictionary<string, SecurityId> _marketIds = new(StringComparer.OrdinalIgnoreCase);

	private string RegisterMarket(SecurityId security)
	{
		var symbol = security.ToCurrency();
		_marketIds[symbol] = security;
		return symbol;
	}

	private SecurityId ResolveMarket(string symbol)
		=> _marketIds.TryGetValue(symbol, out var security) ? security : symbol.ToStockSharp();

	private readonly CachedSynchronizedDictionary<long, SecurityId> _level1 = new();

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (!mdMsg.IsSubscribe)
		{
			_level1.Remove(mdMsg.OriginalTransactionId);
			return;
		}

		if (mdMsg.From != null || mdMsg.To < CurrentTime)
			throw new NotSupportedException("Bitstamp does not publish historical Level1 snapshots.");

		if (mdMsg.Count is not <= 0)
		{
			var ticker = await _httpClient.GetTicker(mdMsg.SecurityId.ToCurrency(), cancellationToken);
			await SendOutMessageAsync(ticker.ToLevel1(mdMsg.SecurityId, mdMsg.TransactionId), cancellationToken);

			if (!mdMsg.IsHistoryOnly())
				_level1.Add(mdMsg.TransactionId, mdMsg.SecurityId);
		}

		await SendSubscriptionResultAsync(mdMsg, cancellationToken);
	}

	private async ValueTask RefreshTickersAsync(CancellationToken cancellationToken)
	{
		var subscriptions = _level1.CachedPairs;
		var client = _httpClient;

		if (subscriptions.Length == 0 || client == null)
			return;

		if (subscriptions.Length == 1)
		{
			var (id, security) = subscriptions[0];
			var ticker = await client.GetTicker(security.ToCurrency(), cancellationToken);

			if (_level1.ContainsKey(id))
				await SendOutMessageAsync(ticker.ToLevel1(security, id), cancellationToken);

			return;
		}

		// The bulk response has a market name including the slash, even for long asset codes.
		var tickers = await client.GetTickers(cancellationToken);
		var byMarket = tickers.Where(t => !t.Market.IsEmpty()).ToDictionary(t => t.Market, StringComparer.OrdinalIgnoreCase);

		foreach (var (id, security) in subscriptions)
		{
			if (_level1.ContainsKey(id) && byMarket.TryGetValue(security.SecurityCode, out var ticker))
				await SendOutMessageAsync(ticker.ToLevel1(security, id), cancellationToken);
		}
	}

	private ValueTask SessionOnNewTrade(string pair, Trade trade, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = ResolveMarket(pair),
			TradeId = trade.Id,
			TradePrice = (decimal)trade.Price,
			TradeVolume = (decimal)trade.Amount,
			ServerTime = trade.Time,
			OriginSide = trade.Type.ToSide(),
		}, cancellationToken);
	}

	private ValueTask SessionOnNewOrderBook(string pair, OrderBook book, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new QuoteChangeMessage
		{
			SecurityId = ResolveMarket(pair),
			Bids = book.Bids.Select(e => new QuoteChange(e.Price, e.Size)).ToArray(),
			Asks = book.Asks.Select(e => new QuoteChange(e.Price, e.Size)).ToArray(),
			ServerTime = book.Time,
		}, cancellationToken);
	}

	private ValueTask SessionOnNewOrderLog(string pair, OrderStates state, Order order, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.OrderLog,
			SecurityId = ResolveMarket(pair),
			ServerTime = order.Time,
			OrderVolume = (decimal)order.Amount,
			OrderPrice = (decimal)order.Price,
			OrderId = order.Id,
			Side = order.Type.ToSide(),
			OrderState = state,
		}, cancellationToken);
	}

	internal static async IAsyncEnumerable<Ohlc> ReadHistoryAsync(DateTime from, DateTime to, TimeSpan frame, long remaining, TimeSpan delay,
		Func<DateTime, ValueTask<IEnumerable<Ohlc>>> loadPage, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
	{
		while (from <= to && remaining > 0)
		{
			var start = from;
			var page = await loadPage(start);

			foreach (var candle in page.OrderBy(c => c.Time))
			{
				cancellationToken.ThrowIfCancellationRequested();

				if (candle.Time < from)
					continue;

				if (candle.Time > to)
					yield break;

				yield return candle;

				if (--remaining == 0 || to - candle.Time < frame)
					yield break;

				// Bitstamp includes the requested start. Advance by one frame, even when the feed repeats a row.
				from = candle.Time + frame;
			}

			if (start == from)
				yield break;

			await delay.Delay(cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var currency = RegisterMarket(mdMsg.SecurityId);

		if (mdMsg.IsSubscribe)
		{
			var step = (int)mdMsg.GetTimeFrame().TotalSeconds;

			if (mdMsg.From is not null || mdMsg.To is not null)
			{
				var from = mdMsg.From ?? DateTime.Today;
				var to = mdMsg.To ?? DateTime.UtcNow;
				var snapshotTime = DateTime.UtcNow;
				ValueTask<IEnumerable<Ohlc>> LoadPage(DateTime start)
				{
					snapshotTime = DateTime.UtcNow;
					return _httpClient.GetOhlc(currency, step, 1000, start, cancellationToken);
				}

				await foreach (var candle in ReadHistoryAsync(from, to, mdMsg.GetTimeFrame(), mdMsg.Count ?? long.MaxValue, IterationInterval, LoadPage, cancellationToken))
					await SendOutMessageAsync(candle.ToCandleMessage(mdMsg, snapshotTime), cancellationToken);
			}

			// bitstamp does not support web sockets for candles
			await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
		}
		else
		{
			// bitstamp does not support web sockets for candles
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var currency = RegisterMarket(mdMsg.SecurityId);

		if (mdMsg.IsSubscribe)
		{
			if (!mdMsg.IsHistoryOnly())
				await _pusherClient.SubscribeOrderBook(mdMsg.TransactionId, currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
			await _pusherClient.UnSubscribeOrderBook(mdMsg.OriginalTransactionId, currency, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnOrderLogSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var currency = RegisterMarket(mdMsg.SecurityId);

		if (mdMsg.IsSubscribe)
		{
			if (!mdMsg.IsHistoryOnly())
				await _pusherClient.SubscribeOrderLog(mdMsg.TransactionId, currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
			await _pusherClient.UnSubscribeOrderLog(mdMsg.OriginalTransactionId, currency, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var currency = RegisterMarket(mdMsg.SecurityId);

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is not null || mdMsg.To is not null)
			{
				var from = mdMsg.From ?? DateTime.Today;
				var to = mdMsg.To ?? DateTime.UtcNow;

				var trades = await _httpClient.GetTransactions(currency, "day", cancellationToken);

				foreach (var trade in trades.OrderBy(t => t.Time))
				{
					cancellationToken.ThrowIfCancellationRequested();

					if (trade.Time < from)
						continue;

					if (trade.Time > to)
						break;

					await SendOutMessageAsync(new ExecutionMessage
					{
						DataTypeEx = DataType.Ticks,
						SecurityId = mdMsg.SecurityId,
						TradeId = trade.Id,
						TradePrice = (decimal)trade.Price,
						TradeVolume = trade.Amount.ToDecimal(),
						ServerTime = trade.Time,
						OriginSide = trade.Type.ToSide(),
						OriginalTransactionId = mdMsg.TransactionId
					}, cancellationToken);
				}
			}

			if (!mdMsg.IsHistoryOnly())
				await _pusherClient.SubscribeTrades(mdMsg.TransactionId, currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			await _pusherClient.UnSubscribeTrades(mdMsg.OriginalTransactionId, currency, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		var secTypes = lookupMsg.GetSecurityTypes();
		var left = lookupMsg.Count ?? long.MaxValue;

		foreach (var info in await _httpClient.GetPairsInfo(cancellationToken))
		{
			cancellationToken.ThrowIfCancellationRequested();

			var secMsg = info.ToSecurityMessage(lookupMsg.TransactionId);
			_marketIds[info.UrlSymbol] = secMsg.SecurityId;

			if (!secMsg.IsMatch(lookupMsg, secTypes))
				continue;

			await SendOutMessageAsync(secMsg, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionFinishedAsync(lookupMsg.TransactionId, cancellationToken);
	}
}
