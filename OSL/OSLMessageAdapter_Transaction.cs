namespace StockSharp.OSL;

public partial class OSLMessageAdapter
{
	private string Portfolio => $"OSL_{Key.ToId()}";

	private void ValidateAccount(string portfolio)
	{
		if (_symbols == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);
		if (Key.IsEmpty() || Secret.IsEmpty())
			throw new InvalidOperationException("OSL HK API credentials are required for private requests.");
		if (!portfolio.IsEmpty() && !portfolio.EqualsIgnoreCase(Portfolio))
			throw new InvalidOperationException($"Unknown OSL HK portfolio '{portfolio}'.");
	}

	private static Sides Side(string side) => side?.ToUpperInvariant() switch
	{
		"BUY" => Sides.Buy,
		"SELL" => Sides.Sell,
		_ => throw new InvalidDataException($"Unknown OSL HK side {side}."),
	};

	private Task<T> QueryAsync<T>(string path, CancellationToken token)
		=> _client.SendAsync<T>(HttpMethod.Get, "/api/v5/" + path, null, Key, Secret, token);

	/// <inheritdoc />
	protected override async ValueTask RegisterOrderAsync(OrderRegisterMessage regMsg, CancellationToken cancellationToken)
	{
		ValidateAccount(regMsg.PortfolioName);
		var symbol = Symbol(regMsg.SecurityId);
		var type = regMsg.OrderType ?? OrderTypes.Limit;
		if (type is not (OrderTypes.Limit or OrderTypes.Market) || regMsg.Condition != null ||
			regMsg.MarginMode != null || regMsg.TillDate != null || regMsg.MinOrderVolume != null ||
			(regMsg.VisibleVolume != null && regMsg.VisibleVolume != regMsg.Volume))
			throw new NotSupportedException(LocalizedStrings.OrderUnsupportedType.Put(type, regMsg.TransactionId));

		if (regMsg.Volume <= 0 || (type == OrderTypes.Limit && regMsg.Price <= 0))
			throw new ArgumentException("Expected a positive quantity and a positive limit price.", nameof(regMsg));

		var clientId = regMsg.UserOrderId.IsEmpty() ? regMsg.TransactionId.ToString(CultureInfo.InvariantCulture) : regMsg.UserOrderId;
		var request = new JObject
		{
			["symbol"] = symbol,
			["type"] = type == OrderTypes.Limit ? "LIMIT" : "MARKET",
			["side"] = regMsg.Side switch
			{
				Sides.Buy => "BUY",
				Sides.Sell => "SELL",
				_ => throw new ArgumentOutOfRangeException(nameof(regMsg)),
			},
			["quantity"] = regMsg.Volume.ToString(CultureInfo.InvariantCulture),
			["newClientOrderId"] = clientId,
			["newOrderRespType"] = "RESULT",
		};

		if (type == OrderTypes.Limit)
		{
			request["price"] = regMsg.Price.ToString(CultureInfo.InvariantCulture);
			request["timeInForce"] = (regMsg.TimeInForce ?? TimeInForce.PutInQueue, regMsg.PostOnly == true) switch
			{
				(TimeInForce.PutInQueue, true) => "POST_ONLY",
				(TimeInForce.PutInQueue, false) => "GTC",
				(TimeInForce.CancelBalance, false) => "IOC",
				(TimeInForce.MatchOrCancel, false) => "FOK",
				_ => throw new NotSupportedException("Post-only cannot be combined with IOC or FOK."),
			};
		}
		else if (regMsg.PostOnly == true || regMsg.TimeInForce != null)
			throw new NotSupportedException("OSL HK market orders do not accept time in force.");

		var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		if (!_pendingOrders.TryAdd((symbol, clientId), pending))
			throw new InvalidOperationException("An OSL HK order with the same client identifier is pending.");

		try
		{
			var order = await _client.SendAsync<SpotOrder>(HttpMethod.Post, "/api/v5/order", request, Key, Secret, cancellationToken);
			if (order.OrderId <= 0 || !symbol.EqualsIgnoreCase(order.Symbol))
				throw new InvalidDataException("Invalid OSL HK order acknowledgement.");

			_orders[regMsg.TransactionId] = (symbol, order.OrderId);
			_transactions[order.OrderId] = regMsg.TransactionId;
			await SendOrderAsync(order, regMsg.TransactionId, cancellationToken);
		}
		finally
		{
			_pendingOrders.TryRemove((symbol, clientId), out _);
			pending.TrySetResult();
		}
	}

	/// <inheritdoc />
	protected override async ValueTask CancelOrderAsync(OrderCancelMessage cancelMsg, CancellationToken cancellationToken)
	{
		ValidateAccount(cancelMsg.PortfolioName);
		var tracked = _orders.GetValueOrDefault(cancelMsg.OriginalTransactionId);
		var symbol = cancelMsg.SecurityId.SecurityCode.IsEmpty() ? tracked.Symbol : Symbol(cancelMsg.SecurityId);
		var id = cancelMsg.OrderId?.ToString(CultureInfo.InvariantCulture) ?? cancelMsg.OrderStringId;
		if (symbol.IsEmpty() || !ValidateSecurityId(cancelMsg.SecurityId) ||
			(tracked.Symbol != null && (tracked.Symbol != symbol || (!id.IsEmpty() && id != tracked.OrderId.ToString(CultureInfo.InvariantCulture)))))
			throw new ArgumentException("Missing or conflicting OSL HK order identity.", nameof(cancelMsg));

		if (id.IsEmpty() && tracked.OrderId != 0)
			id = tracked.OrderId.ToString(CultureInfo.InvariantCulture);

		var request = new JObject { ["symbol"] = symbol };
		if (!id.IsEmpty())
			request["orderId"] = id;
		else if (!cancelMsg.UserOrderId.IsEmpty())
			request["origClientOrderId"] = cancelMsg.UserOrderId;
		else
			throw new ArgumentException("An OSL HK order identifier is required.", nameof(cancelMsg));

		var order = await _client.SendAsync<SpotOrder>(HttpMethod.Delete, "/api/v5/order", request, Key, Secret, cancellationToken);
		if (order.Symbol != symbol || (!id.IsEmpty() && order.OrderId.ToString(CultureInfo.InvariantCulture) != id))
			throw new InvalidDataException("OSL HK returned a different order.");

		await SendOrderAsync(order, cancelMsg.TransactionId, cancellationToken);
	}

	private static OrderStates State(SpotOrder order) => order.Status switch
	{
		"NEW" or "PARTIALLY_FILLED" or "PENDING_CANCEL" => OrderStates.Active,
		"FILLED" or "CANCELED" or "CANCELLED" or "EXPIRED" => OrderStates.Done,
		"REJECTED" => OrderStates.Failed,
		_ => throw new InvalidDataException($"Unknown OSL HK status {order.Status}."),
	};

	private ValueTask SendOrderAsync(SpotOrder order, long transactionId, CancellationToken token)
	{
		var state = State(order);
		var volume = order.OrigQty ?? order.Quantity;
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Transactions,
			HasOrderInfo = true,
			TransactionId = _transactions.GetValueOrDefault(order.OrderId),
			OriginalTransactionId = transactionId,
			OrderId = order.OrderId,
			UserOrderId = order.ClientOrderId,
			PortfolioName = Portfolio,
			SecurityId = ToSecurityId(order.Symbol),
			ServerTime = Time(order.UpdateTime),
			Side = Side(order.Side),
			OrderType = (order.OrderType ?? order.Type) == "MARKET" ? OrderTypes.Market : OrderTypes.Limit,
			OrderState = state,
			OrderPrice = order.Price ?? 0,
			AveragePrice = order.AvgPrice is > 0 ? order.AvgPrice : null,
			OrderVolume = volume,
			Balance = volume - order.ExecutedQty,
			TimeInForce = order.TimeInForce switch
			{
				"IOC" => TimeInForce.CancelBalance,
				"FOK" => TimeInForce.MatchOrCancel,
				"GTC" or "POST_ONLY" => TimeInForce.PutInQueue,
				_ => null,
			},
			PostOnly = order.TimeInForce == "POST_ONLY",
			Error = state == OrderStates.Failed ? new InvalidOperationException(order.RejectReason ?? order.Status) : null,
		}, token);
	}

	/// <inheritdoc />
	protected override ValueTask PortfolioLookupAsync(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		var previous = new Dictionary<string, Balance>();
		async ValueTask PublishAsync(Balance asset, CancellationToken token)
		{
			if ((previous.TryGetValue(asset.Asset, out var old) && (old == asset || old.UpdateTime > asset.UpdateTime)) ||
				(lookupMsg.SecurityId is SecurityId id && !id.SecurityCode.IsEmpty() && id != ToSecurityId(asset.Asset)))
				return;

			await SendOutMessageAsync(new PositionChangeMessage
			{
				PortfolioName = Portfolio,
				SecurityId = ToSecurityId(asset.Asset),
				ServerTime = Time(asset.UpdateTime),
				OriginalTransactionId = lookupMsg.TransactionId,
			}
			.TryAdd(PositionChangeTypes.CurrentValue, asset.Available, true)
			.TryAdd(PositionChangeTypes.BlockedValue, asset.Total - asset.Available, true), token);
			previous[asset.Asset] = asset;
		}

		var announced = false;
		return SubscribeAsync(lookupMsg, _privateStream, () =>
		{
			ValidateAccount(lookupMsg.PortfolioName);
			return [new(StreamChannel.Assets, "default")];
		}, async token =>
		{
			ValidateAccount(lookupMsg.PortfolioName);
			var assets = await QueryAsync<Balance[]>("user/balance", token);
			if (!announced)
			{
				await SendOutMessageAsync(new PortfolioMessage
				{
					PortfolioName = Portfolio,
					BoardCode = BoardCodes.OSL,
					OriginalTransactionId = lookupMsg.TransactionId,
				}, token);
				announced = true;
			}

			foreach (var asset in assets)
				await PublishAsync(asset, token);
		}, async (_, rows, token) =>
		{
			foreach (var row in rows)
			{
				var available = (decimal)row["available"];
				var total = available + (decimal)row["frozen"] + (decimal)row["locked"];
				await PublishAsync(new((string)row["coin"], total, available, (long)row["uTime"]), token);
			}
		}, cancellationToken);
	}

	private async Task<List<T>> PagesAsync<T>(string path, Func<T, long> index, CancellationToken token)
	{
		var result = new List<T>();
		long cursor = 0;
		while (true)
		{
			var page = await QueryAsync<T[]>(path + (cursor == 0 ? "" : $"&lastIndex={cursor}"), token);
			result.AddRange(page);
			if (page.Length < 500)
				return result;

			var next = page.Max(index);
			if (next <= cursor)
				throw new InvalidDataException("OSL HK pagination did not advance.");

			cursor = next;
		}
	}

	/// <inheritdoc />
	protected override ValueTask OrderStatusAsync(OrderStatusMessage statusMsg, CancellationToken cancellationToken)
	{
		var orders = new Dictionary<long, SpotOrder>();
		var fills = new Dictionary<long, DateTime>();
		var orderId = statusMsg.OrderId?.ToString(CultureInfo.InvariantCulture) ?? statusMsg.OrderStringId;
		var symbol = statusMsg.IsSubscribe && !statusMsg.SecurityId.SecurityCode.IsEmpty() ? Symbol(statusMsg.SecurityId) : null;
		var since = statusMsg.From;
		var nextCleanup = CurrentTime.AddMinutes(1);
		var skip = statusMsg.Skip ?? 0;
		var left = statusMsg.Count ?? long.MaxValue;

		bool Matches(string code, string side, long id) =>
			(orderId.IsEmpty() || orderId == id.ToString(CultureInfo.InvariantCulture)) &&
			(symbol == null || symbol == code) &&
			(statusMsg.SecurityIds.Length == 0 || statusMsg.SecurityIds.Contains(ToSecurityId(code))) &&
			(statusMsg.Side == null || statusMsg.Side == Side(side));

		StreamChannel[] Channels()
		{
			ValidateAccount(statusMsg.PortfolioName);
			IEnumerable<string> pairs = symbol == null ? Symbols.Keys : [symbol];
			if (statusMsg.SecurityIds.Length != 0)
				pairs = pairs.Intersect(statusMsg.SecurityIds.Select(Symbol));

			return [.. pairs.Select(s => new StreamChannel(StreamChannel.Orders, s)), new(StreamChannel.Fills, "default")];
		}

		async ValueTask PublishOrderAsync(SpotOrder order, CancellationToken token)
		{
			if (!Matches(order.Symbol, order.Side, order.OrderId) || left <= 0)
				return;

			if (orders.TryGetValue(order.OrderId, out var old) &&
				(old.UpdateTime > order.UpdateTime || old.UpdateTime == order.UpdateTime &&
					State(old) == State(order) && old.ExecutedQty == order.ExecutedQty))
				return;

			if (skip-- <= 0 && (statusMsg.States.Length == 0 || statusMsg.States.Contains(State(order))))
			{
				await SendOrderAsync(order, statusMsg.TransactionId, token);
				left--;
			}

			orders[order.OrderId] = order;
		}

		async ValueTask PublishFillAsync(Fill fill, DateTime seen, CancellationToken token)
		{
			if (!Matches(fill.Symbol, fill.Side, fill.OrderId))
				return;

			if (fills.ContainsKey(fill.TradeId))
			{
				fills[fill.TradeId] = seen;
				return;
			}

			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Transactions,
				TransactionId = _transactions.GetValueOrDefault(fill.OrderId),
				OriginalTransactionId = statusMsg.TransactionId,
				PortfolioName = Portfolio,
				SecurityId = ToSecurityId(fill.Symbol),
				ServerTime = Time(fill.TransactTime),
				OrderId = fill.OrderId,
				TradeId = fill.TradeId,
				Side = Side(fill.Side),
				TradePrice = fill.Price,
				TradeVolume = fill.Qty,
				Commission = -fill.TransactFee,
				CommissionCurrency = fill.FeeAsset,
				IsMarketMaker = fill.IsMaker,
			}, token);
			fills.Add(fill.TradeId, seen);
		}

		async ValueTask SnapshotAsync(CancellationToken token)
		{
			ValidateAccount(statusMsg.PortfolioName);
			var filter = symbol == null ? "" : $"&symbol={symbol}";
			if (!orderId.IsEmpty())
				filter += $"&orderId={Uri.EscapeDataString(orderId)}";

			var until = statusMsg.To ?? CurrentTime;
			var from = since ?? until.AddDays(-1);
			if (until - from > TimeSpan.FromDays(7))
				throw new NotSupportedException("OSL HK order and trade history is limited to seven days per request.");

			var range = $"count=500{filter}&startTime={Milliseconds(from)}&endTime={Milliseconds(until)}";
			var history = await PagesAsync<SpotOrder>($"order/history?{range}", o => o.Id, token);
			if (statusMsg.To == null)
			{
				// Include resting orders placed before the history window.
				history.AddRange(await PagesAsync<SpotOrder>($"active-orders?count=500{filter}", o => o.OrderId, token));

				// An old order can disappear from the active list after a fill or a cancellation.
				var present = history.Select(o => o.OrderId).ToHashSet();
				foreach (var old in orders.Values.Where(o => State(o) == OrderStates.Active && !present.Contains(o.OrderId)))
					history.Add(await QueryAsync<SpotOrder>($"order?symbol={old.Symbol}&orderId={old.OrderId}", token));
			}

			var updates = history.GroupBy(o => o.OrderId).Select(g => g.MaxBy(o => o.UpdateTime)).OrderBy(o => o.UpdateTime);
			foreach (var order in updates)
				await PublishOrderAsync(order, token);

			var trades = await PagesAsync<Fill>($"trades?{range}", t => t.Id, token);
			foreach (var fill in trades.OrderBy(t => t.TransactTime))
				await PublishFillAsync(fill, until, token);

			since = until.AddMinutes(-1);
		}

		return SubscribeAsync(statusMsg, _privateStream, Channels, SnapshotAsync, async (channel, rows, token) =>
		{
			if (CurrentTime >= nextCleanup)
			{
				since = CurrentTime.AddMinutes(-1);
				var cutoff = Milliseconds(since.Value);
				foreach (var pair in fills.Where(p => p.Value < since.Value).ToArray())
					fills.Remove(pair.Key);
				foreach (var pair in orders.Where(p => p.Value.UpdateTime < cutoff && State(p.Value) != OrderStates.Active).ToArray())
					orders.Remove(pair.Key);
				nextCleanup = CurrentTime.AddMinutes(1);
			}

			foreach (var row in rows)
			{
				// The exchange can push an execution before the placement response assigns its order ID.
				var pair = channel.Name == StreamChannel.Fills ? (string)row["symbol"] : channel.Symbol;
				if (_pendingOrders.TryGetValue((pair, (string)row["clientOid"]), out var pending))
					await pending.Task.WaitAsync(token);

				if (channel.Name == StreamChannel.Fills)
				{
					await PublishFillAsync(Fill.FromStream(row), CurrentTime, token);
				}
				else
				{
					var order = SpotOrder.FromStream(row);
					if (order.Symbol != channel.Symbol)
						throw new InvalidDataException("Mismatched OSL HK order symbol.");

					await PublishOrderAsync(order, token);
				}
			}
		}, cancellationToken);
	}
}
