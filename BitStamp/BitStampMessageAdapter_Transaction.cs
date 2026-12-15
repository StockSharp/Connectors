namespace StockSharp.BitStamp;

partial class BitStampMessageAdapter
{
	private string PortfolioName => nameof(BitStamp) + "_" + Key.ToId();

	/// <inheritdoc />
	protected override async ValueTask RegisterOrderAsync(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		var condition = (BitStampOrderCondition)regMsg.Condition;

		switch (regMsg.OrderType)
		{
			case null:
			case OrderTypes.Limit:
			case OrderTypes.Market:
				break;
			case OrderTypes.Conditional:
			{
				if (!condition.IsWithdraw)
					break;

				var withdrawId = await _httpClient.Withdraw(regMsg.SecurityId.SecurityCode, regMsg.Volume, condition.WithdrawInfo, condition.WireType, cancellationToken);

				await SendOutMessageAsync(new ExecutionMessage
				{
					DataTypeEx = DataType.Transactions,
					OrderId = withdrawId,
					ServerTime = CurrentTime,
					OriginalTransactionId = regMsg.TransactionId,
					OrderState = OrderStates.Done,
					HasOrderInfo = true,
				}, cancellationToken);

				await PortfolioLookupAsync(null, cancellationToken);
				return;
			}
			default:
				throw new NotSupportedException(LocalizedStrings.OrderUnsupportedType.Put(regMsg.OrderType, regMsg.TransactionId));
		}

		var price = regMsg.OrderType == OrderTypes.Market ? (decimal?)null : regMsg.Price;

		var result = await _httpClient.RegisterOrder(regMsg.SecurityId.ToCurrency(), regMsg.Side.ToString().ToLowerInvariant(), price, regMsg.Volume, condition?.StopPrice, regMsg.TillDate.IsToday(), regMsg.TimeInForce == TimeInForce.CancelBalance, cancellationToken);

		_orderInfo.Add(result.Id, RefTuple.Create(regMsg.TransactionId, regMsg.Volume));

		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OrderId = result.Id,
			ServerTime = result.Time,
			OriginalTransactionId = regMsg.TransactionId,
			OrderState = OrderStates.Active,
			HasOrderInfo = true,
		}, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderAsync(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		if (cancelMsg.OrderId == null)
			throw new InvalidOperationException(LocalizedStrings.OrderNoExchangeId.Put(cancelMsg.OriginalTransactionId));

		await _httpClient.CancelOrder(cancelMsg.OrderId.Value, cancellationToken);

		await OrderStatusAsync(null, cancellationToken);
		await PortfolioLookupAsync(null, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderGroupAsync(OrderGroupCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		cancelMsg.ValidateScope(security: true, portfolio: true);
		cancelMsg.ValidatePortfolio(PortfolioName);

		var symbol = cancelMsg.SecurityId == default ? null : cancelMsg.SecurityId.ToCurrency();
		await _httpClient.CancelAllOrders(symbol, cancellationToken);

		await SendOutMessageAsync(new ExecutionMessage
		{
			ServerTime = CurrentTime,
			DataTypeEx = DataType.Transactions,
			OriginalTransactionId = cancelMsg.TransactionId,
			HasOrderInfo = true,
		}, cancellationToken);

		await OrderStatusAsync(null, cancellationToken);
		await PortfolioLookupAsync(null, cancellationToken);
	}

	private ValueTask ProcessOrder(UserOrder order, decimal balance, long transId, long origTransId, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OrderId = order.Id,
			TransactionId = transId,
			OriginalTransactionId = origTransId,
			OrderPrice = (decimal)order.Price,
			Balance = balance,
			OrderVolume = (decimal)order.Amount,
			Side = order.Type.ToSide(),
			SecurityId = ResolveMarket(order.CurrencyPair),
			ServerTime = transId != 0 ? order.Time : CurrentTime,
			PortfolioName = PortfolioName,
			OrderState = OrderStates.Active,
			HasOrderInfo = true,
		}, cancellationToken);
	}

	private async ValueTask ProcessTrade(UserTransaction transaction, CancellationToken cancellationToken)
	{
		// not trade
		if (transaction.Type != 2)
			throw new InvalidOperationException("type = {0}".Put(transaction.Type));

		var info = _orderInfo.TryGetValue(transaction.OrderId);

		if (info == null/* || info.Second <= 0*/)
			return;

		var (security, price, volume) = transaction.GetTrade();

		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OrderId = transaction.OrderId,
			TradeId = transaction.Id,
			TradePrice = price,
			TradeVolume = volume,
			SecurityId = security,
			ServerTime = transaction.Time.UtcKind(),
			PortfolioName = PortfolioName,
			Commission = transaction.Fee,
			OriginalTransactionId = info.First,
		}, cancellationToken);

		info.Second -= volume;

		if (info.Second < 0)
			throw new InvalidOperationException(LocalizedStrings.OrderBalanceNotEnough.Put(transaction.OrderId, info.Second));

		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OrderId = transaction.OrderId,
			Balance = info.Second,
			OrderState = info.Second > 0 ? OrderStates.Active : OrderStates.Done,
			HasOrderInfo = true,
			SecurityId = security,
			ServerTime = transaction.Time.UtcKind(),
			PortfolioName = PortfolioName,
			OriginalTransactionId = info.First,
		}, cancellationToken);

		if (info.Second == 0)
			_orderInfo.Remove(transaction.OrderId);
	}

	/// <inheritdoc />
	protected override async ValueTask OrderStatusAsync(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		if (statusMsg == null)
		{
			var portfolioRefresh = false;

			var orders = await _httpClient.RequestOpenOrders("all", cancellationToken);

			var ids = _orderInfo.Keys.ToHashSet();

			foreach (var order in orders)
			{
				ids.Remove(order.Id);

				var info = _orderInfo.TryGetValue(order.Id);

				if (info == null)
				{
					info = RefTuple.Create(TransactionIdGenerator.GetNextId(), (decimal)order.Amount);

					_orderInfo.Add(order.Id, info);

					await ProcessOrder(order, (decimal)order.Amount, info.First, 0, cancellationToken);

					portfolioRefresh = true;
				}
				else
				{
					// balance existing orders tracked by trades
				}
			}

			var trades = await GetTrades(cancellationToken);

			foreach (var trade in trades)
			{
				await ProcessTrade(trade, cancellationToken);
			}

			foreach (var id in ids)
			{
				// can be removed from ProcessTrade
				if (!_orderInfo.TryGetAndRemove(id, out var info))
					return;

				await SendOutMessageAsync(new ExecutionMessage
				{
					DataTypeEx = DataType.Transactions,
					HasOrderInfo = true,
					OrderId = id,
					OriginalTransactionId = info.First,
					ServerTime = CurrentTime,
					OrderState = OrderStates.Done,
				}, cancellationToken);

				portfolioRefresh = true;
			}

			if (portfolioRefresh)
				await PortfolioLookupAsync(null, cancellationToken);
		}
		else
		{
			await SendSubscriptionReplyAsync(statusMsg.TransactionId, cancellationToken);

			if (!statusMsg.IsSubscribe)
				return;

			var orders = (await _httpClient.RequestOpenOrders("all", cancellationToken)).ToArray();

			foreach (var order in orders)
			{
				var info = RefTuple.Create(TransactionIdGenerator.GetNextId(), (decimal)order.Amount);

				_orderInfo.Add(order.Id, info);

				await ProcessOrder(order, (decimal)order.Amount, info.First, statusMsg.TransactionId, cancellationToken);
			}

			var trades = await GetTrades(cancellationToken);

			foreach (var trade in trades)
			{
				await ProcessTrade(trade, cancellationToken);
			}

			await SendSubscriptionResultAsync(statusMsg, cancellationToken);
		}
	}

	private async ValueTask<IEnumerable<UserTransaction>> GetTrades(CancellationToken cancellationToken)
	{
		const int pageSize = 100;
		const int maxOffset = 10000;

		var trades = new List<UserTransaction>();

		var offset = 0;

		while (true)
		{
			var batch = await _httpClient.RequestUserTransactions(null, offset, pageSize, cancellationToken);

			var hasLess = false;
			trades.AddRange(batch.Where(t => t.Type == 2).Where(t =>
			{
				if (t.Id > _lastMyTradeId)
					return true;

				hasLess = true;
				return false;
			}).ToArray());

			if (hasLess || batch.Length < pageSize)
				break;

			offset += pageSize;

			if (offset >= maxOffset)
				break;
		}

		if (trades.Count > 0)
		{
			trades = trades.DistinctBy(t => t.Id).OrderBy(t => t.Id).ToList();
			_lastMyTradeId = trades.Last().Id;
		}

		return trades;
	}

	/// <inheritdoc />

	/// <inheritdoc />
	protected override async ValueTask PortfolioLookupAsync(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		if (lookupMsg != null)
		{
			await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

			if (!lookupMsg.IsSubscribe)
				return;
		}

		var transactionId = lookupMsg?.TransactionId ?? 0;

		var pfName = PortfolioName;

		await SendOutMessageAsync(new PortfolioMessage
		{
			PortfolioName = pfName,
			BoardCode = BoardCodes.BitStamp,
			OriginalTransactionId = transactionId,
		}, cancellationToken);

		var tuple = await _httpClient.GetBalances(null, cancellationToken);

		foreach (var pair in tuple.Item1)
		{
			var currValue = pair.Value.First;
			var currPrice = pair.Value.Second;
			var blockValue = pair.Value.Third;

			if (currValue == null && currPrice == null && blockValue == null)
				continue;

			var msg = this.CreatePositionChangeMessage(pfName, pair.Key.ToStockSharp());

			msg.TryAdd(PositionChangeTypes.CurrentValue, currValue, true);
			msg.TryAdd(PositionChangeTypes.CurrentPrice, currPrice, true);
			msg.TryAdd(PositionChangeTypes.BlockedValue, blockValue, true);

			await SendOutMessageAsync(msg, cancellationToken);
		}

		foreach (var pair in tuple.Item2)
		{
			await SendOutMessageAsync(new Level1ChangeMessage
			{
				SecurityId = ResolveMarket(pair.Key),
				ServerTime = CurrentTime
			}.TryAdd(Level1Fields.CommissionTaker, pair.Value), cancellationToken);
		}

		_lastTimeBalanceCheck = CurrentTime;

		if (lookupMsg != null)
			await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}
}
