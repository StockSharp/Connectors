namespace StockSharp.Exmo;

partial class ExmoMessageAdapter
{
	private sealed class Subscription(MarketDataMessage message)
	{
		public long Id { get; } = message.TransactionId;
		public SecurityId SecurityId { get; } = message.SecurityId;
		public string Pair { get; } = message.SecurityId.ToCurrency();
		public int? Depth { get; } = message.MaxDepth;
		public long LastTradeId { get; set; }
	}

	private readonly CachedSynchronizedDictionary<long, Subscription> _orderBookSubscriptions = new();
	private readonly CachedSynchronizedDictionary<long, Subscription> _tradesSubscriptions = new();
	private readonly CachedSynchronizedDictionary<long, Subscription> _level1Subscriptions = new();

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var secTypes = lookupMsg.GetSecurityTypes();
		var skip = Math.Max(0, lookupMsg.Skip ?? 0);
		var left = lookupMsg.Count ?? long.MaxValue;

		foreach (var pair in await _httpClient.GetSymbolsAsync(cancellationToken))
		{
			var symbol = pair.Value;

			var secMsg = new SecurityMessage
			{
				SecurityId = pair.Key.ToStockSharp(),
				OriginalTransactionId = lookupMsg.TransactionId,
				SecurityType = SecurityTypes.CryptoCurrency,
				PriceStep = symbol.PricePrecision?.GetPriceStep(),
				MinVolume = symbol.MinQuantity,
				MaxVolume = symbol.MaxQuantity,
			};

			if (!secMsg.IsMatch(lookupMsg, secTypes) || skip-- > 0)
				continue;

			await SendOutMessageAsync(secMsg, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
		=> SubscribeAsync(mdMsg, _level1Subscriptions, null, cancellationToken);

	/// <inheritdoc />
	protected override ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
		=> SubscribeAsync(mdMsg, _orderBookSubscriptions, ProcessBooksAsync, cancellationToken);

	/// <inheritdoc />
	protected override ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
		=> SubscribeAsync(mdMsg, _tradesSubscriptions, ProcessTicksAsync, cancellationToken);

	private async ValueTask SubscribeAsync(MarketDataMessage message, CachedSynchronizedDictionary<long, Subscription> subscriptions,
		Func<Subscription[], CancellationToken, ValueTask> snapshot, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(message.TransactionId, cancellationToken);

		if (!message.IsSubscribe)
		{
			subscriptions.Remove(message.OriginalTransactionId);
			return;
		}

		var subscription = new Subscription(message);
		if (snapshot != null)
			await snapshot([subscription], cancellationToken);

		subscriptions.Add(subscription.Id, subscription);
		await SendSubscriptionResultAsync(message, cancellationToken);
	}

	private async ValueTask ProcessSubscriptionsAsync(CancellationToken cancellationToken)
	{
		const int maxCount = 20;

		foreach (var group in _orderBookSubscriptions.CachedValues.GroupBy(s => s.Depth))
		{
			foreach (var batch in group.Chunk(maxCount))
				await ProcessBooksAsync(batch, cancellationToken);
		}

		foreach (var batch in _tradesSubscriptions.CachedValues.Chunk(maxCount))
			await ProcessTicksAsync(batch, cancellationToken);

		if (_level1Subscriptions.Count == 0)
			return;

		var infos = await _httpClient.GetTickersAsync(cancellationToken);

		foreach (var sub in _level1Subscriptions.CachedValues)
		{
			if (!infos.TryGetValue(sub.Pair, out var info))
				continue;

			await SendOutMessageAsync(new Level1ChangeMessage
			{
				SecurityId = sub.SecurityId,
				OriginalTransactionId = sub.Id,
				ServerTime = info.Updated,
			}
			.TryAdd(Level1Fields.HighPrice, info.High?.ToDecimal())
			.TryAdd(Level1Fields.LowPrice, info.Low?.ToDecimal())
			.TryAdd(Level1Fields.LastTradePrice, info.LastTrade?.ToDecimal())
			.TryAdd(Level1Fields.Volume, info.Vol?.ToDecimal())
			.TryAdd(Level1Fields.VWAP, info.Avg?.ToDecimal())
			.TryAdd(Level1Fields.BestBidPrice, info.BuyPrice?.ToDecimal())
			.TryAdd(Level1Fields.BestAskPrice, info.SellPrice?.ToDecimal()), cancellationToken);
		}
	}

	private async ValueTask ProcessBooksAsync(Subscription[] batch, CancellationToken cancellationToken)
	{
		var books = await _httpClient.GetOrderBooksAsync(batch.Select(s => s.Pair).Distinct(), batch[0].Depth, cancellationToken);
		var now = CurrentTime;

		foreach (var sub in batch)
		{
			if (!books.TryGetValue(sub.Pair, out var book))
				continue;

			await SendOutMessageAsync(new QuoteChangeMessage
			{
				SecurityId = sub.SecurityId,
				OriginalTransactionId = sub.Id,
				Bids = book.Bids.Select(e => new QuoteChange(e.Price, e.Quantity)).ToArray(),
				Asks = book.Asks.Select(e => new QuoteChange(e.Price, e.Quantity)).ToArray(),
				ServerTime = now,
			}, cancellationToken);
		}
	}

	private async ValueTask ProcessTicksAsync(Subscription[] batch, CancellationToken cancellationToken)
	{
		var trades = await _httpClient.GetTradesAsync(batch.Select(s => s.Pair).Distinct(), cancellationToken);

		foreach (var sub in batch)
		{
			if (!trades.TryGetValue(sub.Pair, out var page))
				continue;

			// Each page contains the latest trades, newest first. Polls overlap.
			foreach (var trade in page.OrderBy(t => t.Id))
			{
				if (trade.Id <= sub.LastTradeId)
					continue;

				await SendOutMessageAsync(new ExecutionMessage
				{
					DataTypeEx = DataType.Ticks,
					OriginalTransactionId = sub.Id,
					SecurityId = sub.SecurityId,
					TradeId = trade.Id,
					OriginSide = trade.Type.ToSide(),
					TradePrice = trade.Price,
					TradeVolume = trade.Quantity,
					ServerTime = trade.Time,
				}, cancellationToken);

				sub.LastTradeId = trade.Id;
			}
		}
	}
}
