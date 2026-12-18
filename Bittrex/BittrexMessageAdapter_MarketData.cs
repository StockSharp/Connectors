namespace StockSharp.Bittrex;

public partial class BittrexMessageAdapter
{
	private readonly HashSet<SecurityId> _wsSubscriptions = [];
	private readonly SynchronizedSet<SecurityId> _wsBookSubscriptions = [];
	private readonly SynchronizedSet<SecurityId> _wsTradesSubscriptions = [];

	private bool _summarySubscribed;

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		if (mdMsg.IsSubscribe && !_summarySubscribed)
		{
			if (!await _pusherClient.SubscribeToSummaryDeltasAsync(cancellationToken))
				throw new InvalidOperationException(LocalizedStrings.SubscribedError);

			_summarySubscribed = true;
		}

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
	}

	// Trades and order book updates share one hub subscription per market for the session.
	private async ValueTask SubscribeToExchangeDeltasAsync(SecurityId secId, CancellationToken cancellationToken)
	{
		if (_wsSubscriptions.Contains(secId))
			return;

		if (!await _pusherClient.SubscribeToExchangeDeltasAsync(secId.ToSymbol(), cancellationToken))
			throw new InvalidOperationException(LocalizedStrings.SubscribedError);

		_wsSubscriptions.Add(secId);
	}

	/// <inheritdoc />
	protected override async ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;

		if (!mdMsg.IsSubscribe)
		{
			_wsBookSubscriptions.Remove(secId);
			await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);
			return;
		}

		await SubscribeToExchangeDeltasAsync(secId, cancellationToken);
		var book = await _pusherClient.QueryExchangeStateAsync(secId.ToSymbol(), cancellationToken);

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);
		await ProcessOrderBookAsync(secId, book, QuoteChangeStates.SnapshotComplete, cancellationToken);
		_wsBookSubscriptions.TryAdd(secId);
		await SendSubscriptionResultAsync(mdMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		if (!mdMsg.IsSubscribe)
		{
			_wsTradesSubscriptions.Remove(secId);
			await SendSubscriptionReplyAsync(transId, cancellationToken);
			return;
		}

		if (mdMsg.To == null)
		{
			await SubscribeToExchangeDeltasAsync(secId, cancellationToken);
			_wsTradesSubscriptions.TryAdd(secId);
		}

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		if (mdMsg.To != null)
		{
			var trades = await _httpClient.GetMarketHistoryAsync(secId.ToSymbol(), cancellationToken);

			foreach (var trade in trades.OrderBy(t => t.Id))
			{
				await SendOutMessageAsync(new ExecutionMessage
				{
					DataTypeEx = DataType.Ticks,
					SecurityId = secId,
					TradeId = trade.Id,
					TradePrice = trade.Price,
					TradeVolume = trade.Quantity,
					ServerTime = trade.Timestamp.UtcKind(),
					OriginSide = trade.OrderType.ToSide(),
					OriginalTransactionId = transId,
				}, cancellationToken);
			}
		}

		await SendSubscriptionResultAsync(mdMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			var tf = mdMsg.GetTimeFrame();
			var tfName = tf.ToNative();

			var candles = await _httpClient.GetCandlesAsync(secId.ToSymbol(), tfName, (long?)mdMsg.From?.ToUnix(false), cancellationToken);

			foreach (var candle in candles)
			{
				await ProcessCandleAsync(candle, secId, tf, transId, cancellationToken);
			}

			await SendSubscriptionFinishedAsync(transId, cancellationToken);
		}
	}

	private ValueTask ProcessCandleAsync(Candle candle, SecurityId securityId, TimeSpan timeFrame, long originTransId, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new TimeFrameCandleMessage
		{
			SecurityId = securityId,
			TypedArg = timeFrame,
			OpenPrice = candle.Open.ToDecimal() ?? 0,
			ClosePrice = candle.Close.ToDecimal() ?? 0,
			HighPrice = candle.High.ToDecimal() ?? 0,
			LowPrice = candle.Low.ToDecimal() ?? 0,
			TotalVolume = candle.Volume24H.ToDecimal() ?? 0,
			OpenTime = candle.Timestamp,
			State = CandleStates.Finished,
			OriginalTransactionId = originTransId,
		}, cancellationToken);
	}

	private async ValueTask SessionOnNewTrade(string currencyPair, WsFill trade, CancellationToken cancellationToken)
	{
		var secId = currencyPair.ToStockSharp();

		if (!_wsTradesSubscriptions.Contains(secId))
			return;

		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = secId,
			TradeId = trade.Id,
			TradePrice = trade.Rate,
			TradeVolume = trade.Quantity,
			OriginSide = trade.OrderType.ToSide(),
			ServerTime = CurrentTime,
		}, cancellationToken);
	}

	private ValueTask SessionOnOrderBookChanged(WsOrderBook wsBook, CancellationToken cancellationToken)
	{
		var secId = wsBook.Market.ToStockSharp();

		return _wsBookSubscriptions.Contains(secId)
			? ProcessOrderBookAsync(secId, wsBook, QuoteChangeStates.Increment, cancellationToken)
			: default;
	}

	private ValueTask ProcessOrderBookAsync(SecurityId secId, WsOrderBook book, QuoteChangeStates state, CancellationToken cancellationToken)
	{
		static QuoteChange ToChange(WsOrderBookEntry entry)
			=> new(entry.Rate, entry.Type == 1 ? 0 : entry.Quantity);

		return SendOutMessageAsync(new QuoteChangeMessage
		{
			SecurityId = secId,
			Bids = [.. book.Bids?.Select(ToChange) ?? []],
			Asks = [.. book.Asks?.Select(ToChange) ?? []],
			State = state,
			ServerTime = CurrentTime,
		}, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		var secTypes = lookupMsg.GetSecurityTypes();
		var left = lookupMsg.Count ?? long.MaxValue;

		var currencies = (await _httpClient.GetCurrenciesAsync(cancellationToken)).ToDictionary(c => c.Currency, StringComparer.InvariantCultureIgnoreCase);

		var markets = (await _httpClient.GetMarketsAsync(cancellationToken)).ToArray();

		foreach (var market in markets)
		{
			var secMsg = new SecurityMessage
			{
				SecurityId = market.MarketName.ToStockSharp(),
				Name = market.MarketCurrencyLong,
				MinVolume = market.MinTradeSize,
				OriginalTransactionId = lookupMsg.TransactionId
			}
			.TryFillUnderlyingId(market.BaseCurrency.ToUpperInvariant())
			.FillDefaultCryptoFields();

			if (!secMsg.IsMatch(lookupMsg, secTypes))
				continue;

			await SendOutMessageAsync(secMsg, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	private ValueTask SessionOnTickerChanged(WsTicker ticker, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new Level1ChangeMessage
		{
			SecurityId = ticker.Market.ToStockSharp(),
			ServerTime = ticker.TimeStamp,
		}
		.TryAdd(Level1Fields.HighPrice, ticker.High)
		.TryAdd(Level1Fields.LowPrice, ticker.Low)
		.TryAdd(Level1Fields.ClosePrice, ticker.Last)
		.TryAdd(Level1Fields.BestBidPrice, ticker.Bid)
		.TryAdd(Level1Fields.BestAskPrice, ticker.Ask)
		.TryAdd(Level1Fields.BidsCount, ticker.OpenBuyOrders)
		.TryAdd(Level1Fields.AsksCount, ticker.OpenSellOrders)
		.TryAdd(Level1Fields.Volume, ticker.Volume), cancellationToken);
	}
}
