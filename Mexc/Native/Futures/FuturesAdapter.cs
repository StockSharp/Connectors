namespace StockSharp.Mexc.Native.Futures;

using System.Runtime.CompilerServices;

using StockSharp.Mexc.Native.Futures.Model;

class FuturesAdapter : NativeAdapter
{
	private readonly HttpClient _httpClient;
	private readonly SocketClient _socketClient;
	private readonly SynchronizedDictionary<string, long> _candleTransIds = new(StringComparer.InvariantCultureIgnoreCase);
	private readonly SynchronizedDictionary<string, BookInfo<OrderBook>> _bookInfos = new(StringComparer.InvariantCultureIgnoreCase);
	private bool _portfolioSubscribed;
	private bool _ordersSubscribed;

	public FuturesAdapter(MexcMessageAdapter adapter, Authenticator authenticator)
		: base(authenticator, adapter.TransactionIdGenerator, BoardCodes.MexcFutures, SecurityTypes.Future)
	{
		_httpClient = new(adapter, authenticator) { Parent = this };
		_socketClient = new(adapter, authenticator, adapter.ReConnectionSettings.WorkingTime) { Parent = this };

		SubscribePusherClient();
	}

	protected override void DisposeManaged()
	{
		UnsubscribePusherClient();

		_httpClient.Dispose();
		_socketClient.Dispose();

		base.DisposeManaged();
	}

	private void SubscribePusherClient()
	{
		_socketClient.StateChanged += SessionOnStateChanged;
		_socketClient.Error += SessionOnPusherError;
		_socketClient.TickerReceived += SessionOnTickerReceived;
		_socketClient.TradeReceived += SessionOnTradeReceived;
		_socketClient.OrderBookReceived += SessionOnOrderBookReceived;
		_socketClient.CandleReceived += SessionOnCandleReceived;
		_socketClient.PositionsReceived += SessionOnPositionsReceived;
		_socketClient.OrderReceived += SessionOnOrderReceived;
		_socketClient.UserTradeReceived += SessionOnUserTradeReceived;
		_socketClient.BalancesReceived += SessionOnBalancesReceived;
	}

	private void UnsubscribePusherClient()
	{
		_socketClient.StateChanged -= SessionOnStateChanged;
		_socketClient.Error -= SessionOnPusherError;
		_socketClient.TickerReceived -= SessionOnTickerReceived;
		_socketClient.TradeReceived -= SessionOnTradeReceived;
		_socketClient.OrderBookReceived -= SessionOnOrderBookReceived;
		_socketClient.CandleReceived -= SessionOnCandleReceived;
		_socketClient.PositionsReceived -= SessionOnPositionsReceived;
		_socketClient.OrderReceived -= SessionOnOrderReceived;
		_socketClient.UserTradeReceived -= SessionOnUserTradeReceived;
		_socketClient.BalancesReceived -= SessionOnBalancesReceived;
	}

	private ValueTask SessionOnStateChanged(ConnectionStates state, CancellationToken cancellationToken)
	{
		if (state == ConnectionStates.Reconnecting)
		{
			// A snapshot requested by the old socket must not reach the restored subscription.
			using (_bookInfos.EnterScope())
			{
				foreach (var (symbol, info) in _bookInfos.ToArray())
					_bookInfos[symbol] = new(info.Depth);
			}
		}

		return SendOutConnectionStateAsync(state, cancellationToken);
	}

	public override ValueTask ConnectAsync(CancellationToken cancellationToken)
	{
		_portfolioSubscribed = false;
		_ordersSubscribed = false;
		return _socketClient.Connect(cancellationToken);
	}

	public override ValueTask DisconnectAsync(CancellationToken cancellationToken)
	{
		_portfolioSubscribed = false;
		_ordersSubscribed = false;
		return _socketClient.DisconnectAsync(cancellationToken);
	}

	public override async IAsyncEnumerable<SecurityMessage> SecurityLookup(SecurityLookupMessage lookupMsg, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var exchangeInfo = await _httpClient.GetExchangeInfo(cancellationToken);

		foreach (var symbol in exchangeInfo.Symbols)
		{
			if (symbol.Status != "TRADING")
				continue;

			var lotFilter = symbol.Filters?.FirstOrDefault(f => f.FilterType == "LOT_SIZE");
			var priceFilter = symbol.Filters?.FirstOrDefault(f => f.FilterType == "PRICE_FILTER");

			yield return new SecurityMessage
			{
				SecurityId = symbol.SymbolName.ToStockSharp(BoardCode),
				MinVolume = lotFilter?.MinQty?.ToDecimal(),
				MaxVolume = lotFilter?.MaxQty?.ToDecimal(),
				VolumeStep = lotFilter?.StepSize?.ToDecimal(),
				PriceStep = priceFilter?.TickSize?.ToDecimal(),
				OriginalTransactionId = lookupMsg.TransactionId,
				Decimals = symbol.QuantityPrecision,
				SecurityType = SecType,
				ExpiryDate = symbol.DeliveryDate,
			}.TryFillUnderlyingId(symbol.BaseAsset);
		}
	}

	public override async ValueTask Level1(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var symbol = mdMsg.SecurityId.ToFuturesWsSymbol();

		if (mdMsg.IsSubscribe)
		{
			await _socketClient.SubscribeTicker(mdMsg.TransactionId, symbol, cancellationToken);
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			await _socketClient.UnsubscribeTicker(mdMsg.OriginalTransactionId, symbol, cancellationToken);
		}
	}

	public override async ValueTask OrderBook(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var symbol = mdMsg.SecurityId.ToFuturesWsSymbol();
		var depth = mdMsg.MaxDepth ?? 20;

		if (mdMsg.IsSubscribe)
		{
			_bookInfos.Add(symbol, new(depth));
			await _socketClient.SubscribeOrderBook(mdMsg.TransactionId, symbol, cancellationToken);
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_bookInfos.Remove(symbol);
			await _socketClient.UnsubscribeOrderBook(mdMsg.OriginalTransactionId, symbol, cancellationToken);
		}
	}

	public override async ValueTask Ticks(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var symbol = mdMsg.SecurityId.ToFuturesWsSymbol();

		if (mdMsg.IsSubscribe)
		{
			await _socketClient.SubscribeTrades(mdMsg.TransactionId, symbol, cancellationToken);
			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			await _socketClient.UnsubscribeTrades(mdMsg.OriginalTransactionId, symbol, cancellationToken);
		}
	}

	public override async ValueTask TFCandles(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var symbol = mdMsg.SecurityId.ToFuturesWsSymbol();
		var tf = mdMsg.GetTimeFrame().ToNative();

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is DateTime from)
			{
				var to = mdMsg.To ?? DateTime.UtcNow;
				var left = mdMsg.Count ?? long.MaxValue;

				const int maxCount = 1000;

				while (from < to)
				{
					var needBreak = true;
					var snapshotTime = DateTime.UtcNow;
					var candles = await _httpClient.GetCandles(symbol, tf, (long)from.ToUnix(false), (long)to.ToUnix(false), maxCount, cancellationToken);

					foreach (var candle in candles.OrderBy(c => c.OpenTime))
					{
						var time = candle.OpenTime;

						if (time <= from)
							continue;

						if (time > to)
						{
							needBreak = true;
							break;
						}

						await SendOutMessageAsync(candle.ToCandleMessage(mdMsg.TransactionId, snapshotTime), cancellationToken);

						if (--left <= 0)
						{
							needBreak = true;
							break;
						}

						needBreak = false;
						from = candle.CloseTime;
					}

					if (needBreak || candles.Length < maxCount)
						break;
				}
			}

			if (!mdMsg.IsHistoryOnly())
			{
				_candleTransIds[$"{tf}_{symbol}"] = mdMsg.TransactionId;
				await _socketClient.SubscribeCandles(mdMsg.TransactionId, symbol, tf, cancellationToken);
			}

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			await _socketClient.UnsubscribeCandles(mdMsg.OriginalTransactionId, symbol, tf, cancellationToken);
		}
	}

	public override async ValueTask RegisterOrder(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		var symbol = regMsg.SecurityId.ToFuturesWsSymbol();

		switch (regMsg.OrderType)
		{
			case null:
			case OrderTypes.Limit:
			case OrderTypes.Market:
				break;
			default:
				throw new NotSupportedException(LocalizedStrings.OrderUnsupportedType.Put(regMsg.OrderType, regMsg.TransactionId));
		}

		var positionSide = regMsg.Side == Sides.Buy ? "LONG" : "SHORT";

		await _httpClient.PlaceOrder(symbol, regMsg.Side.ToNative(), regMsg.OrderType.ToNative(),
			regMsg.TimeInForce.ToNative(), regMsg.Volume, regMsg.Price,
			regMsg.PositionEffect == OrderPositionEffects.CloseOnly, positionSide,
			regMsg.TransactionId.ToRequestId(), cancellationToken);
	}

	public override async ValueTask CancelOrder(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		await _httpClient.CancelOrder(cancelMsg.SecurityId.ToFuturesWsSymbol(), cancelMsg.OrderId,
			cancelMsg.OriginalTransactionId.ToRequestId(), cancellationToken);
	}

	public override async ValueTask CancelGroupOrder(OrderGroupCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		await _httpClient.CancelAllOrders(cancelMsg.SecurityId.ToFuturesWsSymbol(), cancellationToken);
	}

	public override ValueTask ReplaceOrder(OrderReplaceMessage replaceMsg, CancellationToken cancellationToken)
	{
		throw new NotSupportedException("MEXC Futures doesn't support order replacement");
	}

	public override async ValueTask PortfolioLookup(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		if (!lookupMsg.IsSubscribe)
		{
			_portfolioSubscribed = false;
			await RefreshPrivateSubscriptions(lookupMsg.OriginalTransactionId, cancellationToken);
			return;
		}

		await SendOutMessageAsync(new PortfolioMessage
		{
			PortfolioName = PortfolioName,
			BoardCode = BoardCode,
			OriginalTransactionId = lookupMsg.TransactionId
		}, cancellationToken);

		var accountInfo = await _httpClient.GetAccountInfo(cancellationToken);

		if (accountInfo?.Assets is not null)
			await ProcessBalances(lookupMsg.TransactionId, accountInfo.Assets, cancellationToken);

		if (accountInfo?.Positions is not null)
			await ProcessPositions(lookupMsg.TransactionId, accountInfo.Positions, cancellationToken);

		if (!lookupMsg.IsHistoryOnly())
		{
			_portfolioSubscribed = true;
			await RefreshPrivateSubscriptions(lookupMsg.TransactionId, cancellationToken);
		}
	}

	public override async ValueTask OrderStatus(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		if (!statusMsg.IsSubscribe)
		{
			_ordersSubscribed = false;
			await RefreshPrivateSubscriptions(statusMsg.OriginalTransactionId, cancellationToken);
			return;
		}

		var orders = await _httpClient.GetOpenOrders(null, cancellationToken);
		await ProcessOrders(statusMsg.TransactionId, orders, cancellationToken);

		if (!statusMsg.IsHistoryOnly())
		{
			_ordersSubscribed = true;
			await RefreshPrivateSubscriptions(statusMsg.TransactionId, cancellationToken);
		}
	}

	private ValueTask RefreshPrivateSubscriptions(long transId, CancellationToken cancellationToken)
	{
		return _socketClient.EnsurePrivateSubscriptions(
			transId,
			orders: _ordersSubscribed,
			deals: _ordersSubscribed,
			positions: _portfolioSubscribed,
			assets: _portfolioSubscribed,
			cancellationToken);
	}

	private async ValueTask ProcessOrders(long originTransId, Order[] orders, CancellationToken cancellationToken)
	{
		foreach (var order in orders)
		{
			if (!order.ClientOrderId.TryToTransId(out var transId))
				continue;

			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				HasOrderInfo = true,
				SecurityId = order.Symbol.ToStockSharp(BoardCode),
				ServerTime = originTransId > 0 ? order.Time : order.UpdateTime,
				TransactionId = originTransId > 0 ? transId : 0,
				OriginalTransactionId = originTransId > 0 ? originTransId : transId,
				OrderType = order.Type.ToOrderType(),
				OrderId = order.OrderId,
				OrderVolume = order.OrigQty?.ToDecimal(),
				Balance = (order.OrigQty - order.ExecutedQty)?.ToDecimal(),
				Side = order.Side.ToSide(),
				OrderPrice = order.Price?.ToDecimal() ?? 0,
				PortfolioName = PortfolioName,
				OrderState = order.Status.ToOrderState(),
				TimeInForce = order.TimeInForce?.ToTimeInForce(),
				PositionEffect = order.ReduceOnly == true ? OrderPositionEffects.CloseOnly : null,
			}, cancellationToken);
		}
	}

	private async ValueTask ProcessPositions(long transId, Position[] positions, CancellationToken cancellationToken)
	{
		foreach (var position in positions)
		{
			if ((position.PositionAmt ?? 0) == 0)
				continue;

			await SendOutMessageAsync(new PositionChangeMessage
			{
				PortfolioName = PortfolioName,
				SecurityId = position.Symbol.ToStockSharp(BoardCode),
				ServerTime = position.UpdateTime,
				OriginalTransactionId = transId,
			}
			.TryAdd(PositionChangeTypes.CurrentValue, position.PositionAmt?.ToDecimal(), true)
			.TryAdd(PositionChangeTypes.AveragePrice, position.EntryPrice?.ToDecimal(), true)
			.TryAdd(PositionChangeTypes.UnrealizedPnL, position.UnRealizedProfit?.ToDecimal(), true)
			.TryAdd(PositionChangeTypes.Leverage, position.Leverage?.ToDecimal(), true)
			, cancellationToken);
		}
	}

	private async ValueTask ProcessBalances(long transId, Balance[] balances, CancellationToken cancellationToken)
	{
		foreach (var balance in balances)
		{
			if ((balance.AvailableBalance ?? 0) == 0 && (balance.BalanceValue ?? 0) == 0)
				continue;

			await SendOutMessageAsync(new PositionChangeMessage
			{
				PortfolioName = PortfolioName,
				SecurityId = balance.Asset.ToStockSharp(BoardCode),
				ServerTime = balance.UpdateTime ?? CurrentTime,
				OriginalTransactionId = transId,
			}
			.TryAdd(PositionChangeTypes.CurrentValue, balance.AvailableBalance?.ToDecimal(), true)
			.TryAdd(PositionChangeTypes.BlockedValue, (balance.BalanceValue - balance.AvailableBalance)?.ToDecimal(), true)
			.TryAdd(PositionChangeTypes.UnrealizedPnL, balance.CrossUnPnl?.ToDecimal(), true)
			, cancellationToken);
		}
	}

	private ValueTask SessionOnPositionsReceived(Position[] positions, CancellationToken cancellationToken)
	{
		return ProcessPositions(0, positions, cancellationToken);
	}

	private ValueTask SessionOnOrderReceived(Order order, CancellationToken cancellationToken)
	{
		return ProcessOrders(0, [order], cancellationToken);
	}

	private ValueTask SessionOnUserTradeReceived(UserTrade trade, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			SecurityId = trade.Symbol.ToStockSharp(BoardCode),
			ServerTime = trade.Time,
			TradeId = trade.Id,
			TradePrice = trade.Price?.ToDecimal(),
			TradeVolume = trade.Qty?.ToDecimal(),
			OrderId = trade.OrderId,
			IsMarketMaker = trade.Maker,
			Commission = trade.Commission?.ToDecimal(),
			CommissionCurrency = trade.CommissionAsset,
		}, cancellationToken);
	}

	private ValueTask SessionOnBalancesReceived(Balance[] balances, CancellationToken cancellationToken)
	{
		return ProcessBalances(0, balances, cancellationToken);
	}

	private ValueTask SessionOnTickerReceived(Ticker ticker, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new Level1ChangeMessage
		{
			SecurityId = ticker.Symbol.ToStockSharp(BoardCode),
			ServerTime = CurrentTime,
		}
		.TryAdd(Level1Fields.LastTradePrice, ticker.LastPrice?.ToDecimal())
		.TryAdd(Level1Fields.Change, ticker.PriceChangePercent?.ToDecimal())
		.TryAdd(Level1Fields.HighPrice, ticker.HighPrice?.ToDecimal())
		.TryAdd(Level1Fields.LowPrice, ticker.LowPrice?.ToDecimal())
		.TryAdd(Level1Fields.Volume, ticker.Volume?.ToDecimal())
		, cancellationToken);
	}

	private ValueTask SessionOnTradeReceived(Trade trade, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = trade.Symbol.ToStockSharp(BoardCode),
			ServerTime = trade.Time,
			TradeId = trade.Id,
			TradePrice = trade.Price?.ToDecimal(),
			TradeVolume = trade.Qty?.ToDecimal(),
			OriginSide = trade.IsBuyerMaker ? Sides.Sell : Sides.Buy,
		}, cancellationToken);
	}

	private ValueTask SendBookAsync(OrderBook book, QuoteChangeStates state, CancellationToken cancellationToken)
		=> SendOutMessageAsync(new QuoteChangeMessage
		{
			ServerTime = book.EventTime,
			SecurityId = book.Symbol.ToStockSharp(BoardCode),
			SeqNum = book.FinalUpdateId,
			Bids = book.Bids,
			Asks = book.Asks,
			State = state,
		}, cancellationToken);

	private ValueTask SessionOnOrderBookReceived(OrderBook book, CancellationToken cancellationToken)
	{
		if (!_bookInfos.TryGetValue(book.Symbol, out var info))
			return default;

		bool restore;

		using (info.Sync.EnterScope())
		{
			if (book.FinalUpdateId < info.NextId)
				return default;

			if (info.IsRestoring)
			{
				info.AddIncrement(book.FirstUpdateId, book.FinalUpdateId, book);
				return default;
			}

			restore = book.FirstUpdateId > info.NextId;

			if (restore)
				info.IsRestoring = true;
			else
				info.NextId = book.FinalUpdateId + 1;
		}

		if (!restore)
			return SendBookAsync(book, QuoteChangeStates.Increment, cancellationToken);

		// Keep reading the shared futures socket while the REST snapshot is in flight.
		_ = RestoreOrderBookAsync(book, info, cancellationToken);
		return default;
	}

	private async Task RestoreOrderBookAsync(OrderBook first, BookInfo<OrderBook> info, CancellationToken cancellationToken)
	{
		var symbol = first.Symbol;

		bool isCurrent() => !cancellationToken.IsCancellationRequested && _bookInfos.TryGetValue(symbol, out var current) && current == info;

		try
		{
			var nextId = info.NextId;
			(long firstId, long lastId, OrderBook book)[] pending = [(first.FirstUpdateId, first.FinalUpdateId, first)];

			while (isCurrent())
			{
				foreach (var (firstId, lastId, book) in pending)
				{
					if (firstId > nextId)
					{
						var snapshot = await GetSnapshotAsync(symbol, info.Depth, firstId, cancellationToken);

						if (!isCurrent())
							return;

						nextId = snapshot.FinalUpdateId + 1;
						await SendBookAsync(snapshot, QuoteChangeStates.SnapshotComplete, cancellationToken);
					}

					// Volumes are absolute. A batch that straddles the snapshot is still applicable.
					if (lastId < nextId)
						continue;

					if (!isCurrent())
						return;

					await SendBookAsync(book, QuoteChangeStates.Increment, cancellationToken);
					nextId = lastId + 1;
				}

				using (info.Sync.EnterScope())
				{
					if (info.Increments.Count == 0)
					{
						info.NextId = nextId;
						info.FinishRestore();
						return;
					}

					pending = info.Increments.CopyAndClear();
				}
			}
		}
		catch (Exception ex)
		{
			using (info.Sync.EnterScope())
			{
				info.NextId = 0;
				info.FinishRestore();
			}

			if (isCurrent())
				await SendOutErrorAsync(ex, cancellationToken);
		}
	}

	private async Task<OrderBook> GetSnapshotAsync(string symbol, int depth, long firstId, CancellationToken cancellationToken)
	{
		// REST can trail the stream. Wait one batch interval before asking for a newer snapshot.
		const int maxAttempts = 3;

		for (var attempt = 1; ; attempt++)
		{
			var snapshot = await _httpClient.GetOrderBook(symbol, depth, cancellationToken);

			if (snapshot.FinalUpdateId >= firstId - 1)
				return snapshot;

			if (attempt == maxAttempts)
				throw new InvalidOperationException($"MEXC depth {symbol} snapshot ends at {snapshot.FinalUpdateId}, batch starts at {firstId}.");

			await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
		}
	}

	private ValueTask SessionOnCandleReceived(CandleStream candle, CancellationToken cancellationToken)
	{
		if (!_candleTransIds.TryGetValue($"{candle.Kline.Interval}_{candle.Symbol}", out var transId))
			return default;

		return SendOutMessageAsync(new TimeFrameCandleMessage
		{
			OpenPrice = (decimal)candle.Kline.Open,
			ClosePrice = (decimal)candle.Kline.Close,
			HighPrice = (decimal)candle.Kline.High,
			LowPrice = (decimal)candle.Kline.Low,
			TotalVolume = (decimal)candle.Kline.Volume,
			OpenTime = candle.Kline.OpenTime,
			State = candle.Kline.IsClosed ? CandleStates.Finished : CandleStates.Active,
			OriginalTransactionId = transId,
		}, cancellationToken);
	}

	private ValueTask SessionOnPusherError(Exception error, CancellationToken cancellationToken)
	{
		return SendOutErrorAsync(error, cancellationToken);
	}
}
