namespace StockSharp.cTrader;

public partial class cTraderMessageAdapter
{
	private readonly SynchronizedDictionary<(long account, long symbol), Dictionary<long, ProtoOAPosition>> _positions = new();

	/// <inheritdoc />
	protected override async ValueTask RegisterOrderAsync(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		var condition = (cTraderOrderCondition)regMsg.Condition;

		var req = new ProtoOANewOrderReq
		{
			CtidTraderAccountId = regMsg.PortfolioName.ToAccountId(),
			ClientOrderId = regMsg.TransactionId.To<string>(),
			TradeSide = regMsg.Side.ToNative(),
			OrderType = regMsg.OrderType.ToNative(condition),
			Volume = regMsg.Volume.ToOrderVolume(),
			SymbolId = regMsg.SecurityId.NativeAsInt,
		};

		if (regMsg.Price > 0)
			req.LimitPrice = (double)regMsg.Price;

		if (regMsg.Slippage is decimal slippage)
			req.BaseSlippagePrice = (double)slippage;

		if (!regMsg.Comment.IsEmpty())
			req.Comment = regMsg.Comment;

		if (condition?.TakeProfit is decimal takeProfit)
			req.TakeProfit = (double)takeProfit;

		if (condition?.StopLoss is decimal stopLoss)
			req.StopLoss = (double)stopLoss;

		if (regMsg.TillDate is DateTime expiration)
			req.ExpirationTimestamp = (long)expiration.ToUnix(false);

		if (regMsg.TimeInForce is TimeInForce tif)
			req.TimeInForce = tif.ToNative();

		await _client.SendMessage(req, regMsg.TransactionId.To<string>(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ReplaceOrderAsync(OrderReplaceMessage replaceMsg, CancellationToken cancellationToken)
	{
		if (replaceMsg.OldOrderId is null)
			throw new InvalidOperationException(LocalizedStrings.OrderNoExchangeId.Put(replaceMsg.OriginalTransactionId));

		var condition = (cTraderOrderCondition)replaceMsg.Condition;

		var req = new ProtoOAAmendOrderReq
		{
			CtidTraderAccountId = replaceMsg.PortfolioName.ToAccountId(),
			OrderId = replaceMsg.OldOrderId.Value,
			Volume = replaceMsg.Volume.ToOrderVolume(),
		};

		if (replaceMsg.Price > 0)
			req.LimitPrice = (double)replaceMsg.Price;

		if (condition?.TakeProfit is decimal takeProfit)
			req.TakeProfit = (double)takeProfit;

		if (condition?.StopLoss is decimal stopLoss)
			req.StopLoss = (double)stopLoss;

		if (replaceMsg.TillDate is DateTime expiration)
			req.ExpirationTimestamp = (long)expiration.ToUnix(false);

		await _client.SendMessage(req, replaceMsg.TransactionId.To<string>(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderAsync(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		if (cancelMsg.OrderId is null)
			throw new InvalidOperationException(LocalizedStrings.OrderNoExchangeId.Put(cancelMsg.OriginalTransactionId));

		var req = new ProtoOACancelOrderReq
		{
			CtidTraderAccountId = cancelMsg.PortfolioName.ToAccountId(),
			OrderId = cancelMsg.OrderId.Value,
		};

		await _client.SendMessage(req, cancelMsg.TransactionId.To<string>(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask PortfolioLookupAsync(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		if (lookupMsg is null)
			throw new ArgumentNullException(nameof(lookupMsg));

		if (lookupMsg.IsSubscribe)
		{
			await SendOutMessageAsync(new PortfolioMessage
			{
				PortfolioName = lookupMsg.PortfolioName.IsEmpty(_accountId.ToPortfolioName()),
				OriginalTransactionId = lookupMsg.TransactionId,
			}, cancellationToken);

			await _client.SendMessage(new ProtoOAReconcileReq
			{
				CtidTraderAccountId = lookupMsg.PortfolioName.TryToAccountId() ?? _accountId,
			}, lookupMsg.TransactionId.To<string>(), cancellationToken);
		}
		else
		{
			await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OrderStatusAsync(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		if (statusMsg is null)
			throw new ArgumentNullException(nameof(statusMsg));

		if (statusMsg.IsSubscribe)
		{
			var now = DateTime.UtcNow;

			var req = new ProtoOAOrderListReq
			{
				CtidTraderAccountId = statusMsg.PortfolioName.TryToAccountId() ?? _accountId,
				FromTimestamp = (long)(statusMsg.From ?? now.AddDays(-1)).ToUnix(false),
				ToTimestamp = (long)(statusMsg.To ?? now).ToUnix(false)
			};

			_subscriptions[statusMsg.TransactionId] = (statusMsg.TypedClone(), true);
			await _client.SendMessage(req, statusMsg.TransactionId.To<string>(), cancellationToken);
		}
		else
		{
			await SendSubscriptionReplyAsync(statusMsg.TransactionId, cancellationToken);
		}
	}

	private async Task OnOrderListResponse(long transId, ProtoOAOrderListRes msg)
	{
		if (!_subscriptions.TryGetValue(transId, out var t))
			return;

		if (t.isFirstTime)
		{
			await SendSubscriptionReplyAsync(transId, CancellationToken.None);

			_subscriptions[transId] = (t.subscription, false);
		}

		var statusMsg = (OrderStatusMessage)t.subscription;
		var left = statusMsg.Count ?? long.MaxValue;
		var pfName = msg.CtidTraderAccountId.ToPortfolioName();

		foreach (var order in msg.Order)
		{
			if (!long.TryParse(order.ClientOrderId, out var orderTransId))
				continue;

			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				OriginalTransactionId = transId,
				SecurityId = new() { NativeAsInt = order.TradeData.SymbolId },
				ServerTime = order.TradeData.OpenTimestamp.FromUnix(false),
				TransactionId = orderTransId,
				PortfolioName = pfName,
				HasOrderInfo = true,
				OrderId = order.OrderId,
				Balance = order.HasExecutedVolume && order.TradeData.HasVolume ? (order.TradeData.Volume - order.ExecutedVolume).FromVolume() : null,
				OrderVolume = order.TradeData.HasVolume ? order.TradeData.Volume.FromVolume() : null,
				Side = order.TradeData.TradeSide.FromNative(),
				OrderType = order.HasOrderType ? order.OrderType.FromNative() : null,
				OrderPrice = order.HasLimitPrice ? (decimal)order.LimitPrice : 0,
				OrderState = order.HasOrderStatus ? order.OrderStatus.FromNative() : null,
				AveragePrice = order.HasExecutionPrice ? (decimal)order.ExecutionPrice : null,
				Comment = order.TradeData.HasComment ? order.TradeData.Comment : null,
				ExpiryDate = order.HasExpirationTimestamp ? order.ExpirationTimestamp.FromUnix(false) : null,
				TimeInForce = order.TimeInForce.FromNative(),
				Condition = new cTraderOrderCondition
				{
					StopLoss = order.HasStopLoss ? (decimal)order.StopLoss : null,
					TakeProfit = order.HasTakeProfit ? (decimal)order.TakeProfit : null,
				},
			}, CancellationToken.None);

			if (--left <= 0)
				break;
		}

		if (statusMsg.Count is not null)
			statusMsg.Count = left;

		// TODO
		//if (msg.HasMore)
		//	return;

		_subscriptions.Remove(transId);
		await SendSubscriptionOnlineAsync(transId, CancellationToken.None);
	}

	private async Task OnOrderErrorEvent(long transId, ProtoOAOrderErrorEvent msg)
	{
		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OriginalTransactionId = transId,
			HasOrderInfo = true,
			OrderState = OrderStates.Failed,
			Error = new InvalidOperationException(msg.Description),
		}, CancellationToken.None);
	}

	private async Task OnExecutionEvent(long transId, ProtoOAExecutionEvent msg)
	{
		if (msg.Deal is ProtoOADeal deal)
			await SendOutMessageAsync(deal.ToExecution(transId), CancellationToken.None);

		if (msg.Order is ProtoOAOrder order)
		{
			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				OriginalTransactionId = transId,
				SecurityId = new SecurityId { NativeAsInt = order.TradeData.SymbolId },
				ServerTime = order.HasUtcLastUpdateTimestamp ? order.UtcLastUpdateTimestamp.FromUnix(false) : DateTime.UtcNow,
				HasOrderInfo = true,
				OrderId = order.HasOrderId ? order.OrderId : null,
				OrderState = order.HasOrderStatus ? order.OrderStatus.FromNative() : null,
				Balance = order.TradeData.HasVolume && order.HasExecutedVolume ? (order.TradeData.Volume - order.ExecutedVolume).FromVolume() : null,
				OrderType = order.HasOrderType ? order.OrderType.FromNative() : null,
				Side = order.TradeData.HasTradeSide ? order.TradeData.TradeSide.FromNative() : default,
				TimeInForce = order.HasTimeInForce ? order.TimeInForce.FromNative() : null,
				Comment = order.TradeData.HasComment ? order.TradeData.Comment : null,
			}, CancellationToken.None);
		}

		if (msg.Position is ProtoOAPosition pos)
			await SendOutMessageAsync(ApplyPosition(msg.CtidTraderAccountId, pos), CancellationToken.None);

		if (msg.HasErrorCode)
		{
			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				OriginalTransactionId = transId,
				HasOrderInfo = true,
				OrderState = OrderStates.Failed,
				Error = new InvalidOperationException(msg.ErrorCode),
			}, CancellationToken.None);
		}
	}

	private async Task OnGetPositionUnrealizedPnlResponse(long transId, ProtoOAGetPositionUnrealizedPnLRes msg)
	{
		var now = DateTime.UtcNow;

		foreach (var pnl in msg.PositionUnrealizedPnL)
		{
			await SendOutMessageAsync(new PositionChangeMessage
			{
				PortfolioName = msg.CtidTraderAccountId.ToPortfolioName(),
				SecurityId = SecurityId.Money,
				OriginalTransactionId = transId,
				ServerTime = now,
			}
			.TryAdd(PositionChangeTypes.UnrealizedPnL, Native.Extensions.FromMoney(pnl.NetUnrealizedPnL, msg.HasMoneyDigits ? msg.MoneyDigits : null))
			, CancellationToken.None);
		}
	}

	private async Task OnReconcileResponse(long transId, ProtoOAReconcileRes msg)
	{
		await SendSubscriptionReplyAsync(transId, CancellationToken.None);

		foreach (var change in ReconcilePositions(transId, msg))
			await SendOutMessageAsync(change, CancellationToken.None);

		await SendSubscriptionOnlineAsync(transId, CancellationToken.None);
	}

	internal PositionChangeMessage ApplyPosition(long accountId, ProtoOAPosition pos)
	{
		var key = (accountId, pos.TradeData.SymbolId);

		lock (_positions.SyncRoot)
		{
			var positions = _positions.SafeAdd(key);

			// Execution events carry the current position, including on partial closes.
			if (pos.PositionStatus == ProtoOAPositionStatus.PositionStatusOpen)
				positions[pos.PositionId] = pos;
			else
				positions.Remove(pos.PositionId);

			if (positions.Count == 0)
				_positions.Remove(key);

			return CreatePositionChange(key, positions.Values, pos.UtcLastUpdateTimestamp, 0);
		}
	}

	internal PositionChangeMessage[] ReconcilePositions(long transId, ProtoOAReconcileRes msg)
	{
		var account = msg.CtidTraderAccountId;

		lock (_positions.SyncRoot)
		{
			var symbols = _positions.Keys.Where(k => k.account == account).Select(k => k.symbol).ToHashSet();

			foreach (var symbol in symbols)
				_positions.Remove((account, symbol));

			foreach (var pos in msg.Position)
			{
				if (pos.PositionStatus != ProtoOAPositionStatus.PositionStatusOpen)
					continue;

				symbols.Add(pos.TradeData.SymbolId);
				_positions.SafeAdd((account, pos.TradeData.SymbolId))[pos.PositionId] = pos;
			}

			return symbols.Select(symbol =>
			{
				var key = (account, symbol);
				IEnumerable<ProtoOAPosition> open = _positions.TryGetValue(key, out var positions) ? positions.Values : [];
				return CreatePositionChange(key, open, open.Select(p => p.UtcLastUpdateTimestamp).DefaultIfEmpty().Max(), transId);
			}).ToArray();
		}
	}

	private static PositionChangeMessage CreatePositionChange((long account, long symbol) key, IEnumerable<ProtoOAPosition> positions, long timestamp, long transId)
	{
		var volume = positions.Sum(p => p.GetPosSize().FromVolume());
		var side = volume > 0 ? ProtoOATradeSide.Buy : ProtoOATradeSide.Sell;
		var sameSide = positions.Where(p => p.TradeData.TradeSide == side);
		var quantity = sameSide.Sum(p => p.TradeData.Volume.FromVolume());

		return new PositionChangeMessage
		{
			PortfolioName = key.account.ToPortfolioName(),
			SecurityId = new() { NativeAsInt = key.symbol },
			OriginalTransactionId = transId,
			ServerTime = timestamp.DefaultAsNull()?.FromUnix(false) ?? DateTime.UtcNow,
		}
		.TryAdd(PositionChangeTypes.CurrentValue, volume, true)
		.TryAdd(PositionChangeTypes.Commission, positions.Sum(p => Native.Extensions.FromMoney(p.Commission, p.HasMoneyDigits ? p.MoneyDigits : null)), true)
		.TryAdd(PositionChangeTypes.AveragePrice, volume == 0 || quantity == 0 ? 0m
			: sameSide.Sum(p => p.Price.ToDecimal() * p.TradeData.Volume.FromVolume()) / quantity, true)
		.TryAdd(PositionChangeTypes.OrdersMargin, positions.Sum(p => Native.Extensions.FromMoney(p.UsedMargin, p.HasMoneyDigits ? p.MoneyDigits : null)), true);
	}

	private void OnDealOffsetListResponse(ProtoOADealOffsetListRes msg) { }
	private void OnOrderListByPositionIdResponse(ProtoOAOrderListByPositionIdRes msg) { }
	private void OnOrderDetailsResponse(ProtoOAOrderDetailsRes msg) { }
	private void OnDealListByPositionIdResponse(ProtoOADealListByPositionIdRes msg) { }
	private void OnGetDynamicLeverageResponse(ProtoOAGetDynamicLeverageByIDRes msg) { }
	private void OnMarginCallTriggerEvent(ProtoOAMarginCallTriggerEvent msg) { }
	private void OnMarginCallUpdateEvent(ProtoOAMarginCallUpdateEvent msg) { }
	private void OnMarginCallUpdateResponse(ProtoOAMarginCallUpdateRes msg) { }
	private void OnMarginCallListResponse(ProtoOAMarginCallListRes msg) { }
	private void OnMarginChangedEvent(ProtoOAMarginChangedEvent msg) { }
	private void OnExpectedMarginResponse(ProtoOAExpectedMarginRes msg) { }
	private void OnTrailingSlChangedEvent(ProtoOATrailingSLChangedEvent msg) { }
	private void OnDealListResponse(ProtoOADealListRes msg) { }
	private void OnTraderUpdateEvent(ProtoOATraderUpdatedEvent msg) { }
	private void OnTraderResponse(ProtoOATraderRes msg) { }
	private void OnCashFlowHistoryListResponse(ProtoOACashFlowHistoryListRes msg) { }
}