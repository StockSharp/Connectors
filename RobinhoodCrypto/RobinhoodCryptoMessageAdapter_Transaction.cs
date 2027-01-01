namespace StockSharp.RobinhoodCrypto;

public sealed partial class RobinhoodCryptoMessageAdapter
{
	/// <inheritdoc />
	protected override async ValueTask RegisterOrderAsync(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		var pair = GetPair(regMsg.SecurityId);
		if (!pair.IsApiTradable || pair.QuoteCode != "USD")
			throw new InvalidOperationException("This pair is unavailable for Robinhood Crypto v2 trading.");

		var account = regMsg.PortfolioName.ThrowIfEmpty(nameof(regMsg.PortfolioName));
		var type = regMsg.OrderType ?? OrderTypes.Limit;
		if (type is not (OrderTypes.Market or OrderTypes.Limit) || regMsg.Condition != null ||
			regMsg.MarginMode != null || regMsg.MinOrderVolume != null || regMsg.PostOnly == true ||
			(regMsg.VisibleVolume != null && regMsg.VisibleVolume != regMsg.Volume) ||
			regMsg.TimeInForce is not (null or TimeInForce.PutInQueue) ||
			(regMsg.TillDate != null && !regMsg.TillDate.IsToday()) ||
			(type == OrderTypes.Market && (regMsg.TillDate != null || regMsg.TimeInForce != null)))
			throw new NotSupportedException(LocalizedStrings.OrderUnsupportedType.Put(type, regMsg.TransactionId));

		if (regMsg.Volume <= 0 || regMsg.Volume > pair.MaxOrderSize ||
			(pair.AssetIncrement is > 0 && regMsg.Volume % pair.AssetIncrement != 0) ||
			(type == OrderTypes.Limit && (regMsg.Price <= 0 ||
				(pair.QuoteIncrement is > 0 && regMsg.Price % pair.QuoteIncrement != 0) ||
				regMsg.Price * regMsg.Volume < pair.MinOrderAmount)))
			throw new ArgumentException("Invalid Robinhood Crypto quantity or limit price.", nameof(regMsg));

		var side = regMsg.Side switch
		{
			Sides.Buy => "buy",
			Sides.Sell => "sell",
			_ => throw new ArgumentOutOfRangeException(nameof(regMsg)),
		};

		var selected = (await AccountsAsync(account, cancellationToken)).Single();
		if (!selected.IsApiTradable || !(selected.Status == "active" || selected.Status == "sell_only" && regMsg.Side == Sides.Sell))
			throw new InvalidOperationException("This account does not allow the requested Robinhood Crypto order.");

		var clientId = _clientIds.GetOrAdd(regMsg.TransactionId, _ =>
			regMsg.UserOrderId.IsEmpty() ? Guid.NewGuid() : Guid.Parse(regMsg.UserOrderId));
		if (clientId == Guid.Empty || (!regMsg.UserOrderId.IsEmpty() && Guid.Parse(regMsg.UserOrderId) != clientId) ||
			_transactions.GetOrAdd(clientId, regMsg.TransactionId) != regMsg.TransactionId)
			throw new InvalidOperationException("Conflicting Robinhood Crypto client order ID.");

		var kind = type == OrderTypes.Limit ? "limit" : "market";
		var config = new JObject { ["asset_quantity"] = regMsg.Volume };
		if (type == OrderTypes.Limit)
		{
			config["limit_price"] = regMsg.Price;
			config["time_in_force"] = regMsg.TillDate.IsToday() ? "gfd" : "gtc";
		}

		var request = new JObject
		{
			["symbol"] = pair.Symbol,
			["side"] = side,
			["client_order_id"] = clientId.ToString(),
			["type"] = kind,
			[$"{kind}_order_config"] = config,
		};
		var order = await Client.PostAsync(OrdersPath(account), request, cancellationToken);
		if (order.AccountNumber != account || order.Symbol != pair.Symbol || order.ClientOrderId != clientId ||
			order.Side != side || order.Type != kind)
			throw new InvalidDataException("Robinhood Crypto returned a different order.");

		await SendOrderAsync(order, regMsg.TransactionId, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderAsync(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		var account = cancelMsg.PortfolioName.ThrowIfEmpty(nameof(cancelMsg.PortfolioName));
		_clientIds.TryGetValue(cancelMsg.OriginalTransactionId, out var clientId);
		var id = cancelMsg.OrderStringId.IsEmpty()
			? _orders.Single(p => p.Value.ClientId == clientId && p.Value.Account == account).Key
			: Guid.Parse(cancelMsg.OrderStringId);

		// The cancel endpoint takes only a UUID. Check ownership before sending it.
		if (!_orders.TryGetValue(id, out var tracked) || tracked.Account != account ||
			(clientId != Guid.Empty && clientId != tracked.ClientId) ||
			(!cancelMsg.SecurityId.SecurityCode.IsEmpty() && ToSecurityId(tracked.Symbol) != cancelMsg.SecurityId))
			throw new InvalidOperationException("Load the selected account's open orders before cancelling.");

		var order = await Client.PostAsync($"trading/orders/{id}/cancel/", null, cancellationToken);
		if (order.Id != id || order.AccountNumber != account || order.Symbol != tracked.Symbol || order.ClientOrderId != tracked.ClientId)
			throw new InvalidDataException("Robinhood Crypto returned a different cancellation.");

		await SendOrderAsync(order, cancelMsg.TransactionId, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OrderStatusAsync(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		var seen = new Dictionary<Guid, DateTime>();
		var fills = new HashSet<(Guid Id, Fill Fill, int Index)>();
		var since = statusMsg.From;
		return SubscribeAsync(statusMsg, async token =>
		{
			var accounts = await AccountsAsync(statusMsg.PortfolioName, token);
			var latest = since;
			var skip = statusMsg.Skip ?? 0;
			var count = statusMsg.Count ?? long.MaxValue;
			foreach (var account in accounts)
			{
				var path = OrdersPath(account.AccountNumber);
				if (since is DateTime from)
					path += $"&updated_at_start={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}";
				if (statusMsg.To is DateTime to)
					path += $"&updated_at_end={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";

				var orders = await Client.GetAsync<CryptoOrder>(path, token);
				foreach (var order in orders.OrderBy(o => o.UpdatedAt))
				{
					if (order.AccountNumber != account.AccountNumber)
						throw new InvalidDataException("Robinhood Crypto returned an order for a different account.");

					var security = ToSecurityId(order.Symbol);
					if (seen.TryGetValue(order.Id, out var time) && order.UpdatedAt <= time ||
						(!statusMsg.OrderStringId.IsEmpty() && !order.Id.ToString().EqualsIgnoreCase(statusMsg.OrderStringId)) ||
						(!statusMsg.SecurityId.SecurityCode.IsEmpty() && statusMsg.SecurityId != security) ||
						(statusMsg.SecurityIds.Length > 0 && !statusMsg.SecurityIds.Contains(security)) ||
						(statusMsg.Side != null && statusMsg.Side != GetSide(order)) ||
						(statusMsg.States.Length > 0 && !statusMsg.States.Contains(GetState(order))) || skip-- > 0)
						continue;

					if (count-- <= 0)
						break;

					await SendOrderAsync(order, statusMsg.TransactionId, token);
					var occurrences = new Dictionary<Fill, int>();
					foreach (var fill in order.Executions ?? [])
					{
						var index = occurrences[fill] = occurrences.GetValueOrDefault(fill) + 1;
						if (!fills.Add((order.Id, fill, index)))
							continue;

						await SendOutMessageAsync(new ExecutionMessage
						{
							DataTypeEx = DataType.Transactions,
							TransactionId = _transactions.GetValueOrDefault(order.ClientOrderId),
							OriginalTransactionId = statusMsg.TransactionId,
							OrderStringId = order.Id.ToString(),
							UserOrderId = order.ClientOrderId.ToString(),
							PortfolioName = order.AccountNumber,
							SecurityId = security,
							Side = GetSide(order),
							ServerTime = fill.Timestamp,
							TradeStringId = FormattableString.Invariant($"{order.Id}:{fill.Timestamp.Ticks}:{fill.EffectivePrice:G29}:{fill.Quantity:G29}:{index}"),
							TradePrice = fill.EffectivePrice,
							TradeVolume = fill.Quantity,
						}, token);
					}

					seen[order.Id] = order.UpdatedAt;
					if (latest == null || latest < order.UpdatedAt)
						latest = order.UpdatedAt;
				}
			}

			since = latest;
		}, cancellationToken);
	}

	private static string OrdersPath(string account) => $"trading/orders/?account_number={Uri.EscapeDataString(account)}";

	private async Task<Account[]> AccountsAsync(string portfolio, CancellationToken token)
	{
		var accounts = await Client.GetAsync<Account>("trading/accounts/", token);
		if (portfolio.IsEmpty())
			return [.. accounts];

		return [accounts.Single(a => a.AccountNumber == portfolio)];
	}

	private static Sides GetSide(CryptoOrder order) => order.Side switch
	{
		"buy" => Sides.Buy,
		"sell" => Sides.Sell,
		_ => throw new InvalidDataException($"Unknown Robinhood Crypto side {order.Side}."),
	};

	private static OrderStates GetState(CryptoOrder order) => order.State switch
	{
		"pending" => OrderStates.Pending,
		"open" or "partially_filled" => OrderStates.Active,
		"filled" or "canceled" => OrderStates.Done,
		"failed" => OrderStates.Failed,
		_ => throw new InvalidDataException($"Unknown Robinhood Crypto order status {order.State}."),
	};

	private ValueTask SendOrderAsync(CryptoOrder order, long transactionId, CancellationToken token)
	{
		if (order.Id == Guid.Empty || order.AccountNumber.IsEmpty() || order.Symbol.IsEmpty())
			throw new InvalidDataException("Incomplete Robinhood Crypto order.");

		var state = GetState(order);
		var (type, config) = order.Type switch
		{
			"limit" => (OrderTypes.Limit, order.LimitOrderConfig),
			"market" => (OrderTypes.Market, order.MarketOrderConfig),
			"stop_loss" => (OrderTypes.Conditional, order.StopLossOrderConfig),
			"stop_limit" => (OrderTypes.Conditional, order.StopLimitOrderConfig),
			_ => throw new InvalidDataException($"Unknown Robinhood Crypto order type {order.Type}."),
		};

		if (state is OrderStates.Active or OrderStates.Pending)
			_orders[order.Id] = (order.AccountNumber, order.Symbol, order.ClientOrderId);
		else
			_orders.TryRemove(order.Id, out _);

		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			HasOrderInfo = true,
			TransactionId = _transactions.GetValueOrDefault(order.ClientOrderId),
			OriginalTransactionId = transactionId,
			OrderStringId = order.Id.ToString(),
			UserOrderId = order.ClientOrderId.ToString(),
			PortfolioName = order.AccountNumber,
			SecurityId = ToSecurityId(order.Symbol),
			Side = GetSide(order),
			OrderType = type,
			OrderPrice = config?.LimitPrice ?? config?.StopPrice ?? 0,
			OrderVolume = config?.AssetQuantity,
			Balance = config?.AssetQuantity - order.FilledAssetQuantity,
			AveragePrice = order.AveragePrice,
			Commission = order.FeeCharged,
			OrderState = state,
			ServerTime = order.UpdatedAt,
			Error = state == OrderStates.Failed ? new InvalidOperationException("Robinhood Crypto order failed.") : null,
		}, token);
	}
}
