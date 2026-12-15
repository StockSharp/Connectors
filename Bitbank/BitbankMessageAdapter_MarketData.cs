namespace StockSharp.Bitbank;

public partial class BitbankMessageAdapter
{
	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var secTypes = lookupMsg.GetSecurityTypes();
		var left = lookupMsg.Count ?? long.MaxValue;

		foreach (var ticker in await _httpClient.GetTickersAsync(cancellationToken))
		{
			var secMsg = ticker.Pair.ToStockSharp().FillDefaultCryptoFields();
			secMsg.OriginalTransactionId = lookupMsg.TransactionId;

			if (!secMsg.IsMatch(lookupMsg, secTypes))
				continue;

			await SendOutMessageAsync(secMsg, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var currency = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			await _pusherClient.SubscribeTickerAsync(currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
			await _pusherClient.UnSubscribeTickerAsync(currency, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var currency = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is { } from)
			{
				var to = mdMsg.To ?? CurrentTime;
				var left = mdMsg.Count ?? long.MaxValue;

				for (var date = from.Date; date <= to.Date && left > 0; date = date.AddDays(1))
				{
					var trades = await _httpClient.GetTransactionsAsync(currency, date, cancellationToken);

					foreach (var tick in trades.OrderBy(t => t.ExecutedAt).ThenBy(t => t.Id))
					{
						if (tick.ExecutedAt.Date != date || tick.ExecutedAt < from || tick.ExecutedAt > to)
							continue;

						await ProcessTickAsync(mdMsg.TransactionId, mdMsg.SecurityId, tick, cancellationToken);

						if (--left == 0)
						{
							await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
							return;
						}
					}
				}
			}

			if (!mdMsg.IsHistoryOnly())
				await _pusherClient.SubscribeTradesAsync(currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			await _pusherClient.UnSubscribeTradesAsync(currency, cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var currency = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (mdMsg.IsSubscribe)
		{
			await _pusherClient.SubscribeOrderBookAsync(currency, cancellationToken);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
			await _pusherClient.UnSubscribeOrderBookAsync(currency, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var currency = mdMsg.SecurityId.ToSymbol();

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var tf = mdMsg.GetTimeFrame();
		var tfName = tf.ToNative();

		if (mdMsg.IsSubscribe)
		{
			// the venue serves candles per day, the range is driven by From, To is optional
			if (mdMsg.From is { } from)
			{
				var to = mdMsg.To ?? CurrentTime;
				var left = mdMsg.Count ?? long.MaxValue;
				var annual = HttpClient.UsesAnnualPages(tfName);
				var date = annual ? new DateTime(from.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc) : from.Date;

				while (date <= to && left > 0)
				{
					var snapshotTime = CurrentTime;
					var candles = await _httpClient.GetCandlesAsync(currency, tfName, date, cancellationToken);

					foreach (var candle in candles.OrderBy(c => c.Time))
					{
						var open = candle.Time.FromUnix(false);
						if (open < from || open > to || (annual ? open.Year != date.Year : open.Date != date))
							continue;

						await ProcessCandleAsync(candle, mdMsg.SecurityId, tf, mdMsg.TransactionId, snapshotTime, cancellationToken);

						if (--left == 0)
							break;
					}

					date = annual ? date.AddYears(1) : date.AddDays(1);
				}
			}

			await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
		}
	}

	private ValueTask ProcessCandleAsync(Ohlc candle, SecurityId securityId, TimeSpan timeFrame, long originTransId, DateTime snapshotTime, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(candle.ToCandleMessage(securityId, timeFrame, originTransId, snapshotTime), cancellationToken);
	}

	private ValueTask SessionOnTickerChanged(string currencyPair, Ticker ticker, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new Level1ChangeMessage
		{
			SecurityId = currencyPair.ToStockSharp(),
			ServerTime = ticker.Time,
		}
		.TryAdd(Level1Fields.HighPrice, ticker.High?.ToDecimal())
		.TryAdd(Level1Fields.LowPrice, ticker.Low?.ToDecimal())
		.TryAdd(Level1Fields.LastTradePrice, ticker.Last?.ToDecimal())
		.TryAdd(Level1Fields.BestBidPrice, ticker.Buy?.ToDecimal())
		.TryAdd(Level1Fields.BestAskPrice, ticker.Sell?.ToDecimal())
		.TryAdd(Level1Fields.Volume, ticker.Volume?.ToDecimal()), cancellationToken);
	}

	private ValueTask SessionOnNewTrade(string currencyPair, Trade trade, CancellationToken cancellationToken)
	{
		var secId = currencyPair.ToStockSharp();

		return ProcessTickAsync(0L, secId, trade, cancellationToken);
	}

	private ValueTask ProcessTickAsync(long originalTransId, SecurityId secId, Trade trade, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = secId,
			TradeId = trade.Id,
			TradePrice = trade.Price.ToDecimal(),
			TradeVolume = trade.Amount.ToDecimal(),
			ServerTime = trade.ExecutedAt,
			OriginSide = trade.Side.ToSide(),
			OriginalTransactionId = originalTransId,
		}, cancellationToken);
	}

	private ValueTask SessionOnOrderBookChanged(string currencyPair, OrderBook book, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new QuoteChangeMessage
		{
			SecurityId = currencyPair.ToStockSharp(),
			Bids = [.. book.Bids.Select(e => new QuoteChange((decimal)e.Price, (decimal)e.Size))],
			Asks = [.. book.Asks.Select(e => new QuoteChange((decimal)e.Price, (decimal)e.Size))],
			ServerTime = book.Timestamp,
		}, cancellationToken);
	}
}
