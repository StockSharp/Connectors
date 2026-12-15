namespace StockSharp.Bitexbook;

public partial class BitexbookMessageAdapter
{
	private string PortfolioName => nameof(Bitexbook) + "_" + Key.ToId();

	private readonly SynchronizedDictionary<long, (string Symbol, Sides Side)> _orderInfo = new();

	/// <inheritdoc />
	protected override async ValueTask RegisterOrderAsync(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		var symbol = regMsg.SecurityId.ToNative();

		switch (regMsg.OrderType)
		{
			case null:
			case OrderTypes.Limit:
			case OrderTypes.Market:
				break;
			case OrderTypes.Conditional:
			{
				var condition = (BitexbookOrderCondition)regMsg.Condition;

				if (!condition.IsWithdraw)
					throw new NotSupportedException(LocalizedStrings.OrderUnsupportedType.Put(regMsg.OrderType, regMsg.TransactionId));

				var withdrawId = await _httpClient.Withdraw(symbol, regMsg.Volume, condition.WithdrawInfo, cancellationToken);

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

		var isMarket = regMsg.OrderType == OrderTypes.Market;
		var price = regMsg.OrderType == OrderTypes.Market ? (decimal?)null : regMsg.Price;

		var orderId = await _httpClient.RegisterOrder(symbol, regMsg.Side.ToNative(), price, regMsg.Volume, cancellationToken);

		if (!isMarket)
			_orderInfo.Add(orderId, (symbol, regMsg.Side));

		await SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			OrderId = orderId,
			ServerTime = CurrentTime,
			OriginalTransactionId = regMsg.TransactionId,
			OrderState = isMarket ? OrderStates.Done : OrderStates.Active,
			Balance = isMarket ? 0 : null,
			HasOrderInfo = true,
		}, cancellationToken);

		await PortfolioLookupAsync(null, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderAsync(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		if (cancelMsg.OrderId == null)
			throw new InvalidOperationException(LocalizedStrings.OrderNoExchangeId.Put(cancelMsg.OriginalTransactionId));

		await _httpClient.CancelOrder(cancelMsg.SecurityId.ToNative(), cancelMsg.OrderId.Value, cancellationToken);
		_orderInfo.Remove(cancelMsg.OrderId.Value);

		//SendOutMessage(new ExecutionMessage
		//{
		//	ServerTime = CurrentTime,
		//	DataTypeEx = DataType.Transactions,
		//	OriginalTransactionId = cancelMsg.TransactionId,
		//	OrderState = OrderStates.Done,
		//	HasOrderInfo = true,
		//});

		await OrderStatusAsync(null, cancellationToken);
		await PortfolioLookupAsync(null, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderGroupAsync(OrderGroupCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		cancelMsg.ValidateScope(security: true, side: true, portfolio: true);
		cancelMsg.ValidatePortfolio(PortfolioName);

		var symbol = cancelMsg.SecurityId == default ? null : cancelMsg.SecurityId.ToNative();
		var errors = new List<Exception>();

		// Only orders acknowledged by this adapter have a known venue ID, symbol and side.
		foreach (var (orderId, order) in _orderInfo.ToArray())
		{
			if ((symbol != null && !symbol.EqualsIgnoreCase(order.Symbol)) ||
				(cancelMsg.Side is { } side && side != order.Side))
				continue;

			try
			{
				await _httpClient.CancelOrder(order.Symbol, orderId, cancellationToken);
				_orderInfo.Remove(orderId);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				this.AddErrorLog($"Failed to cancel order {orderId}: {ex.Message}");
				errors.Add(ex);
			}
		}

		if (errors.Count > 0)
		{
			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				OriginalTransactionId = cancelMsg.TransactionId,
				ServerTime = CurrentTime,
				HasOrderInfo = true,
				Error = errors.Count == 1 ? errors[0] : new AggregateException(errors),
			}, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask PortfolioLookupAsync(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		if (lookupMsg != null)
		{
			await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

			if (!lookupMsg.IsSubscribe)
				return;

			await SendOutMessageAsync(new PortfolioMessage
			{
				PortfolioName = PortfolioName,
				BoardCode = BoardCodes.Bitexbook,
				OriginalTransactionId = lookupMsg.TransactionId
			}, cancellationToken);

			await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
			return;
		}

		//ProcessPosition("BTC", balance.Free?.Btc, balance.Freezed?.Btc);
		//ProcessPosition("BCH", balance.Free?.Bch, balance.Freezed?.Bch);
		//ProcessPosition("ETC", balance.Free?.Etc, balance.Freezed?.Etc);
		//ProcessPosition("ETH", balance.Free?.Eth, balance.Freezed?.Eth);
		//ProcessPosition("LTC", balance.Free?.Ltc, balance.Freezed?.Ltc);
		//ProcessPosition("USD", balance.Free?.Usd, balance.Freezed?.Usd);

		_lastTimeBalanceCheck = CurrentTime;
	}

	/// <inheritdoc />
	protected override async ValueTask OrderStatusAsync(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		if (statusMsg == null)
		{

		}
		else
		{
			await SendSubscriptionReplyAsync(statusMsg.TransactionId, cancellationToken);

			await SendSubscriptionResultAsync(statusMsg, cancellationToken);
		}
	}

	private ValueTask ProcessOrder(SecurityId secId, Order order, long transId, long origTransId, OrderStates state, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			HasOrderInfo = true,
			ServerTime = (transId != 0 ? order.CreatedTimestamp : order.ClosedTimestamp) ?? CurrentTime,
			SecurityId = secId,
			TransactionId = transId,
			OriginalTransactionId = origTransId,
			OrderStringId = order.Id,
			OrderVolume = (decimal)order.Volume,
			Balance = order.GetBalance(),
			Side = order.Type.ToSide(),
			OrderPrice = (decimal)(order.Price ?? 0),
			PortfolioName = PortfolioName,
			OrderState = state,
		}, cancellationToken);
	}

	private ValueTask ProcessPosition(string currency, decimal? free, decimal? freezed, CancellationToken cancellationToken)
	{
		if (free == null && freezed == null)
			return default;

		return SendOutMessageAsync(new PositionChangeMessage
		{
			PortfolioName = PortfolioName,
			SecurityId = currency.ToStockSharp(),
			ServerTime = CurrentTime,
		}
		.TryAdd(PositionChangeTypes.CurrentValue, free, true)
		.TryAdd(PositionChangeTypes.BlockedValue, freezed, true), cancellationToken);
	}
}
