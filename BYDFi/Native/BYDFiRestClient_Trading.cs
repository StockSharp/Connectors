namespace StockSharp.BYDFi.Native;

sealed partial class BYDFiRestClient
{
	private static void CheckWallet(string wallet)
	{
		// The contract API always uses the account corresponding to the key.
		if (!wallet.EqualsIgnoreCase("W001"))
			throw new NotSupportedException("BYDFi contract API does not support selecting a sub-wallet.");
	}

	private ValueTask<T> ReadPrivateAsync<T>(string path, BYDFiQueryBuilder query, CancellationToken cancellationToken)
		=> SendPrivateAsync<T>(HttpMethod.Get, "/v1/private/" + path, query?.ToString(), null, cancellationToken);

	private ValueTask<T> WritePrivateAsync<T>(string path, object payload, CancellationToken cancellationToken)
		=> SendPrivateAsync<T>(HttpMethod.Post, "/v1/private/" + path, null, Serialize(payload), cancellationToken);

	public ValueTask<BYDFiBalance[]> GetBalancesAsync(string wallet, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		return ReadPrivateAsync<BYDFiBalance[]>("account/assets", null, cancellationToken);
	}

	public async ValueTask<BYDFiPosition[]> GetPositionsAsync(string wallet, string symbol, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		var positions = await ReadPrivateAsync<BYDFiPosition[]>("position/open_positions",
			new BYDFiQueryBuilder().Add("symbol", symbol?.ToContract()), cancellationToken);

		return [.. positions.Where(p => symbol.IsEmpty() || p.Symbol.EqualsIgnoreCase(symbol.NormalizeSymbol()))];
	}

	private async ValueTask<T[]> ReadPagesAsync<T>(string path, Func<BYDFiQueryBuilder> getQuery,
		int limit, int maximumPageSize, CancellationToken cancellationToken, bool trailing = false)
	{
		var result = new List<T>();
		var size = limit.Min(maximumPageSize);
		long? lastId = null;
		for (var page = 1; result.Count < limit; page++)
		{
			var query = getQuery()
				.Add(trailing ? "pageIndex" : "page_num", page)
				.Add(trailing ? "pageSize" : "page_size", size);

			var items = await ReadPrivateAsync<T[]>(path, query, cancellationToken)
				?? throw new InvalidDataException($"BYDFi returned no data for {path}.");

			if (items.Length == size)
			{
				var id = items[^1] switch
				{
					BYDFiOrder o => (o.TriggerId ?? o.ExchangeId).ToLong(),
					BYDFiUserTrade t => t.Id.ToLong(),
					_ => null,
				};

				if (id == null || id == lastId)
					throw new InvalidDataException($"BYDFi did not advance page {page} for {path}.");

				lastId = id;
			}

			result.AddRange(items.Take(limit - result.Count));
			if (items.Length < size)
				break;
		}

		return [.. result];
	}

	public async ValueTask<BYDFiOrder[]> GetOpenOrdersAsync(string wallet, string symbol, string orderId,
		string clientOrderId, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		var orders = await ReadPagesAsync<BYDFiOrder>("order/list/open_orders", static () => new(),
			int.MaxValue, 100, cancellationToken);
		return [.. orders.Where(order =>
			(symbol.IsEmpty() || order.Symbol.EqualsIgnoreCase(symbol.NormalizeSymbol())) &&
			(orderId.IsEmpty() || order.OrderId.EqualsIgnoreCase(orderId)) &&
			(clientOrderId.IsEmpty() || order.ClientOrderId.EqualsIgnoreCase(clientOrderId)))];
	}

	private static BYDFiQueryBuilder HistoryQuery(string symbol, DateTime? from, DateTime? to)
		=> new BYDFiQueryBuilder()
			.Add("symbol", symbol?.ToContract())
			.Add("start_time", ToTimestamp(from))
			.Add("end_time", ToTimestamp(to));

	public ValueTask<BYDFiOrder[]> GetHistoryOrdersAsync(string wallet, string symbol, DateTime? from,
		DateTime? to, int limit, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
		return ReadPagesAsync<BYDFiOrder>("order/list/history_orders",
			() => HistoryQuery(symbol, from, to).Add("states", "1,2,3,4,5"), limit, 100, cancellationToken);
	}

	public ValueTask<BYDFiUserTrade[]> GetUserTradesAsync(string wallet, string symbol, DateTime? from,
		DateTime? to, int limit, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
		return ReadPagesAsync<BYDFiUserTrade>("order/list/order_deals/v3",
			() => HistoryQuery(symbol, from, to), limit, 1000, cancellationToken);
	}

	public async ValueTask<BYDFiOrder[]> GetTriggersAsync(string wallet, string symbol, DateTime? from, DateTime? to,
		bool activeOnly, int limit, CancellationToken cancellationToken)
	{
		CheckWallet(wallet);
		var end = to ?? DateTime.UtcNow;
		var plans = await ReadPagesAsync<BYDFiOrder>("planorder/list/orders",
			() => HistoryQuery(symbol, from ?? end.AddDays(-7), end).Add("states", activeOnly ? "1" : null),
			limit, 100, cancellationToken);
		var trailing = await ReadPagesAsync<BYDFiOrder>("trackorder/list/orders",
			() => HistoryQuery(symbol, from, to).Add("states", activeOnly ? "0,1" : "0,1,2,3,4"),
			limit, 100, cancellationToken, true);

		foreach (var plan in plans)
			plan.Source = BYDFiOrderSource.Plan;
		foreach (var order in trailing)
			order.Source = BYDFiOrderSource.Trailing;

		return [.. plans.Concat(trailing).Where(order =>
			(symbol.IsEmpty() || order.Symbol.EqualsIgnoreCase(symbol.NormalizeSymbol())) &&
			(!activeOnly || order.Status.ToStockSharpOrderState() == OrderStates.Active))];
	}

	public async ValueTask<BYDFiOrder> PlaceOrderAsync(BYDFiPlaceOrderRequest request, CancellationToken cancellationToken)
	{
		CheckWallet(request.Wallet);
		var symbol = request.Symbol.ToContract();
		var buy = request.Side == BYDFiSides.Buy;
		var close = request.IsReduceOnly == true || request.IsClosePosition == true ||
			request.PositionSide == (buy ? BYDFiPositionSides.Short : BYDFiPositionSides.Long);
		if (close && request.PositionSide == (buy ? BYDFiPositionSides.Long : BYDFiPositionSides.Short))
			throw new InvalidOperationException("The order side would increase the position.");

		if (request.IsClosePosition == true)
			throw new NotSupportedException("BYDFi plan orders require a fixed quantity. Specify a reduce-only quantity.");

		var vol = request.Quantity ?? 0;
		var openType = request.OpenType;
		var leverage = request.Leverage;
		if (vol <= 0 || leverage <= 0 || openType is not (1 or 2))
			throw new ArgumentOutOfRangeException(nameof(request));

		var positionMode = await ReadPrivateAsync<int>("position/position_mode", null, cancellationToken);
		if (positionMode is not (1 or 2))
			throw new InvalidDataException($"Unknown BYDFi position mode '{positionMode}'.");

		if (positionMode == 2 && request.PositionSide != BYDFiPositionSides.Both && !close)
			throw new NotSupportedException("An explicit long or short opening side requires BYDFi hedge mode.");

		var side = buy ? (close ? 2 : 1) : (close ? 4 : 3);
		bool? reduceOnly = positionMode == 2 ? close : null;
		var price = request.Price ?? 0;
		var type = request.Type is BYDFiOrderTypes.Market or BYDFiOrderTypes.StopMarket or BYDFiOrderTypes.TakeProfitMarket or BYDFiOrderTypes.TrailingStopMarket
			? 5
			: request.TimeInForce switch
			{
				BYDFiTimeInForce.PostOnly => 2,
				BYDFiTimeInForce.ImmediateOrCancel => 3,
				BYDFiTimeInForce.FillOrKill => 4,
				_ => 1,
			};
		var trend = request.WorkingType == BYDFiWorkingTypes.MarkPrice ? 2 : 1;

		var source = BYDFiOrderSource.Regular;
		var timestamp = 0L;
		string id;
		if (request.Type == BYDFiOrderTypes.TrailingStopMarket)
		{
			source = BYDFiOrderSource.Trailing;
			id = await WritePrivateAsync<string>("trackorder/place", new
			{
				symbol, vol, leverage, side, openType, trend, positionMode, reduceOnly,
				activePrice = request.ActivationPrice, backType = 1, backValue = request.CallbackRate / 100m,
			}, cancellationToken);
		}
		else if (request.Type is BYDFiOrderTypes.Limit or BYDFiOrderTypes.Market)
		{
			var receipt = await WritePrivateAsync<BYDFiOrderReceipt>("order/create", new
			{
				symbol, price, vol, leverage, side, type, openType, positionMode, reduceOnly,
				externalOid = request.ClientOrderId, positionId = request.PositionId,
			}, cancellationToken);
			id = receipt?.OrderId;
			timestamp = receipt?.Timestamp ?? 0;
		}
		else
		{
			source = BYDFiOrderSource.Plan;
			var stop = request.Type is BYDFiOrderTypes.Stop or BYDFiOrderTypes.StopMarket;
			id = await WritePrivateAsync<string>("planorder/place/v2", new
			{
				symbol, price = request.Price, vol, leverage, side, openType, positionMode, reduceOnly,
				triggerPrice = request.StopPrice, triggerType = buy == stop ? 1 : 2,
				executeCycle = 2, orderType = type, trend,
			}, cancellationToken);
		}

		if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
			throw new InvalidDataException("BYDFi returned no valid order id.");

		return new()
		{
			Source = source, Contract = symbol, Direction = side, Type = type, State = 1,
			ExchangeId = source == BYDFiOrderSource.Regular ? id : null,
			TriggerId = source == BYDFiOrderSource.Regular ? null : id,
			ClientOrderId = request.ClientOrderId, CreateTime = timestamp,
			Price = price.ToString(CultureInfo.InvariantCulture), Quantity = vol.ToString(CultureInfo.InvariantCulture),
		};
	}

	private async ValueTask<BYDFiOrder> FindOrderAsync(string symbol, long? orderId, string clientOrderId, CancellationToken cancellationToken)
	{
		var path = orderId is > 0
			? $"order/get/{orderId}"
			: $"order/external/{symbol.ToContract().DataEscape()}/{clientOrderId.ThrowIfEmpty(nameof(clientOrderId)).DataEscape()}";

		var order = await ReadPrivateAsync<BYDFiOrder>(path, null, cancellationToken);
		if (order?.Symbol != symbol.NormalizeSymbol() || order.OrderId.ToLong() is not > 0 ||
			(orderId != null ? order.OrderId.ToLong() != orderId : order.ClientOrderId != clientOrderId))
			throw new InvalidDataException("BYDFi returned a different order.");

		return order;
	}

	public async ValueTask<BYDFiOrder> EditOrderAsync(BYDFiEditOrderRequest request, CancellationToken cancellationToken)
	{
		CheckWallet(request.Wallet);
		var current = await FindOrderAsync(request.Symbol, request.OrderId, request.ClientOrderId, cancellationToken);
		if (current.Type is not (1 or 2) || current.Status.ToStockSharpOrderState() != OrderStates.Active ||
			current.Side.ToStockSharpSide().ToNative() != request.Side)
			throw new InvalidOperationException("BYDFi can only modify a matching active limit order.");

		var orderId = current.OrderId.ToLong();

		var id = await WritePrivateAsync<string>("order/change_limit_order",
			new { orderId, price = request.Price, vol = request.Quantity }, cancellationToken);
		if (id.ToLong() is not > 0)
			throw new InvalidDataException("BYDFi returned no amended order id.");

		return new()
		{
			Contract = current.Contract, ExchangeId = id, ClientOrderId = current.ClientOrderId,
			Direction = current.Direction, Type = current.Type, State = current.State, ReduceOnly = current.ReduceOnly,
			FilledQuantity = current.FilledQuantity, AveragePrice = current.AveragePrice,
			Price = request.Price.ToString(CultureInfo.InvariantCulture),
			Quantity = request.Quantity.ToString(CultureInfo.InvariantCulture),
		};
	}

	public async ValueTask<BYDFiOrder> CancelOrderAsync(BYDFiCancelOrderRequest request, CancellationToken cancellationToken)
	{
		CheckWallet(request.Wallet);
		var order = request.Existing ?? await FindOrderAsync(request.Symbol, request.OrderId, request.ClientOrderId, cancellationToken);
		var symbol = request.Symbol.ToContract();
		if (order.Symbol != symbol.NormalizeSymbol() || order.OrderId.ToLong() is not > 0 ||
			(request.OrderId != null && request.OrderId != order.OrderId.ToLong()))
			throw new InvalidOperationException("BYDFi cancellation requires a matching contract and order id.");

		var orderId = order.OrderId.ToLong().Value;
		switch (order.Source)
		{
			case BYDFiOrderSource.Plan:
				await WritePrivateAsync<object>("planorder/cancel", new[] { new { symbol, orderId } }, cancellationToken);
				order.State = 2;
				break;
			case BYDFiOrderSource.Trailing:
				await WritePrivateAsync<object>("trackorder/cancel", new { symbol, trackOrderId = orderId }, cancellationToken);
				order.State = 4;
				break;
			case BYDFiOrderSource.Regular:
				var results = await WritePrivateAsync<BYDFiCancelResult[]>("order/cancel", new[] { orderId }, cancellationToken);
				if (results is not [var result] || result?.OrderId != order.OrderId)
					throw new InvalidDataException("BYDFi returned no matching cancellation result.");
				if (result.ErrorCode != 0)
					throw new BYDFiApiException(HttpStatusCode.OK, result.ErrorCode, result.ErrorMessage);

				order.State = 4;
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(request));
		}

		order.UpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		return order;
	}
}
