namespace StockSharp.Binance;

using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Nito.AsyncEx;

public partial class BinanceMessageAdapter
{
	private enum DepthStates
	{
		None,
		Snapshot,
		Incremental,
		Failed,
	}

	private class DepthInfo
	{
		public DepthInfo(BinanceSections section, string symbol, ChannelWriter<DepthInfo> requests)
		{
			if (symbol.IsEmpty())
				throw new ArgumentNullException(nameof(symbol));

			Section = section;
			Symbol = symbol;
			Sequence = new(section.IsCommonFutures());
			Requests = requests ?? throw new ArgumentNullException(nameof(requests));
		}

		public BinanceSections Section { get; }
		public string Symbol { get; }

		public AsyncLock Sync { get; } = new();

		public DepthStates State { get; set; }
		public int ErrorCount { get; set; }

		public DepthSequence Sequence { get; }
		public ChannelWriter<DepthInfo> Requests { get; }

		// When a book that could not be built is asked for again.
		public DateTime RetryAfter { get; set; }

		public List<OrderBook> Increments { get; } = [];
	}

	private readonly SynchronizedDictionary<(BinanceSections, string), DepthInfo> _orderBooks = [];
	private readonly SynchronizedDictionary<(SecurityId, TimeSpan), long> _candleTransactions = [];
	private Channel<DepthInfo> _snapshotRequests;

	private const int _maxFetch = 1000;

	// How long a book that could not be built is left alone: every attempt is a snapshot request, and they count
	// towards the venue's limit.
	private static readonly TimeSpan _depthRetryPause = TimeSpan.FromSeconds(30);

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var secTypes = lookupMsg.GetSecurityTypes();
		var left = lookupMsg.Count ?? long.MaxValue;

		foreach (var section in NonMarginSections)
		{
			var secType = section.ToSecurityType();

			if (secTypes.Count > 0 && !secTypes.Contains(secType))
				continue;

			foreach (var symbol in await _httpClient.GetSymbols(section, cancellationToken))
			{
				cancellationToken.ThrowIfCancellationRequested();

				var priceFilter = symbol.Filters?.FirstOrDefault(f => f.FilterType == "PRICE_FILTER");
				var volFilter = symbol.Filters?.FirstOrDefault(f => f.FilterType == "LOT_SIZE");
				var notionalFilter = symbol.Filters?.FirstOrDefault(f => f.FilterType == "MIN_NOTIONAL");

				var secMsg = new SecurityMessage
				{
					SecurityId = symbol.Name.ToStockSharp(section),
					SecurityType = secType,
					OriginalTransactionId = lookupMsg.TransactionId,
					Decimals = symbol.PricePrecision > 0 ? symbol.PricePrecision : symbol.BaseAssetPrecision,
					PriceStep = priceFilter?.TickSize.To<decimal?>(),
					VolumeStep = volFilter?.StepSize.To<decimal?>(),
					MinVolume = volFilter?.MinQty.To<decimal?>(),
					MaxVolume = volFilter?.MaxQty.To<decimal?>(),
					UnderlyingSecurityMinVolume = notionalFilter?.MinNotional.To<decimal?>(),
					ExpiryDate = symbol.DeliveryDate,
				}.TryFillUnderlyingId(symbol.BaseAsset.ToUpperInvariant());

				if (!secMsg.IsMatch(lookupMsg, secTypes))
					continue;

				await SendOutMessageAsync(secMsg, cancellationToken);

				if (symbol.Status.ToSecurityState() == SecurityStates.Stoped)
				{
					await SendOutMessageAsync(new Level1ChangeMessage
					{
						SecurityId = secMsg.SecurityId,
						ServerTime = CurrentTime
					}.Add(Level1Fields.State, SecurityStates.Stoped), cancellationToken);
				}

				if (--left <= 0)
					break;
			}

			if (left <= 0)
				break;
		}

		await SendSubscriptionFinishedAsync(lookupMsg.TransactionId, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		var (section, symbol) = secId.ToNative();

		if (mdMsg.IsSubscribe)
		{
			if (!mdMsg.IsHistoryOnly())
			{
				_pusherClient.SubscribeTicker(section, symbol);
				_pusherClient.SubscribeBookTicker(section, symbol);
			}

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_pusherClient.UnSubscribeTicker(section, symbol);
			_pusherClient.UnSubscribeBookTicker(section, symbol);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		var (section, symbol) = secId.ToNative();

		var mls = (int?)mdMsg.RefreshSpeed?.TotalMilliseconds ??
			(section == BinanceSections.Futures ? 0 : 100);

		if (mdMsg.IsSubscribe)
		{
			if (!mdMsg.IsHistoryOnly())
			{
				symbol = symbol.ToUpperInvariant();
				_orderBooks[(section, symbol)] = new(section, symbol, _snapshotRequests.Writer);
				_pusherClient.SubscribeOrderBook(section, symbol, mls);
			}

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_orderBooks.Remove((section, symbol.ToUpperInvariant()));
			_pusherClient.UnSubscribeOrderBook(section, symbol, mls);
		}
	}

	internal static async IAsyncEnumerable<HttpTrade> ReadTradeHistoryAsync(
		BinanceSections section, long fromId, DateTime from, DateTime to, long left, TimeSpan interval,
		Func<long, int, CancellationToken, Task<IEnumerable<HttpTrade>>> fetch,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var maxTrades = section.IsCommonFutures() ? 500 : 1000;

		while (left > 0 && from <= to)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var limit = (int)Math.Min(left, maxTrades);
			var trades = (await fetch(fromId, limit, cancellationToken)).OrderBy(t => t.Id).ToArray();
			var start = fromId;

			foreach (var trade in trades)
			{
				cancellationToken.ThrowIfCancellationRequested();

				if (trade.Id < fromId)
					continue;

				if (trade.Time > to)
					yield break;

				// Both the first aggregate's first trade and the REST fromId are inclusive.
				fromId = trade.Id + 1;
				if (trade.Time < from)
					continue;

				yield return trade;
				if (--left == 0)
					yield break;
			}

			if (start == fromId || trades.Length < limit)
				yield break;

			await interval.Delay(cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		var (section, symbol) = secId.ToNative();

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is not null)
			{
				var from = mdMsg.From.Value;
				var to = mdMsg.To ?? DateTime.UtcNow;
				var left = mdMsg.Count ?? long.MaxValue;

				var fromId = await _httpClient.GetFirstTradeIdFromTime(section, symbol, from, cancellationToken);

				if (fromId is not null)
				{
					await foreach (var trade in ReadTradeHistoryAsync(section, fromId.Value, from, to, left, IterationInterval,
						(id, limit, token) => _httpClient.GetHistoricalTrades(section, symbol, id, limit, token), cancellationToken))
					{
						await SendOutMessageAsync(new ExecutionMessage
						{
							DataTypeEx = DataType.Ticks,
							SecurityId = secId,
							TradeId = trade.Id,
							TradePrice = (decimal)trade.Price,
							TradeVolume = (decimal)trade.Quantity,
							ServerTime = trade.Time,
							OriginSide = trade.IsBuyerMaker ? Sides.Sell : Sides.Buy,
							OriginalTransactionId = transId,
						}, cancellationToken);
					}
				}
			}

			if (!mdMsg.IsHistoryOnly())
				_pusherClient.SubscribeTrades(section, symbol);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_pusherClient.UnSubscribeTrades(section, symbol);
		}
	}

	internal static async IAsyncEnumerable<TimeFrameCandleMessage> ReadCandleHistoryAsync(
		MarketDataMessage mdMsg, TimeSpan interval, Func<DateTime> serverTime,
		Func<DateTime, CancellationToken, Task<IEnumerable<HttpOhlc>>> fetch,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var tf = mdMsg.GetTimeFrame();
		var from = mdMsg.From.Value;
		var to = mdMsg.To ?? DateTime.UtcNow;
		var left = mdMsg.Count ?? long.MaxValue;

		while (left > 0 && from <= to)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// A response can arrive after a candle closes while still containing its earlier partial snapshot.
			var snapshotTime = serverTime();
			var candles = (await fetch(from, cancellationToken)).OrderBy(t => t.StartTime).ToArray();

			if (candles.Length == 0)
				from = from.AddDays(1);
			else
			{
				// The requested lower bound is inclusive. Only a candle actually sent can be a duplicate.
				DateTime? last = null;
				foreach (var candle in candles)
				{
					cancellationToken.ThrowIfCancellationRequested();
					var timestamp = candle.StartTime.FromUnix(false);

					if (timestamp > to)
						yield break;

					if (timestamp < from || timestamp <= last)
						continue;

					yield return candle.ToCandleMessage(mdMsg, snapshotTime);
					if (--left == 0)
						yield break;

					last = timestamp;
				}

				if (last is null)
					yield break;

				from = last.Value + tf;
			}

			if (from <= to)
				await interval.Delay(cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		await SendSubscriptionReplyAsync(transId, cancellationToken);

		var (section, symbol) = secId.ToNative();

		var tf = mdMsg.GetTimeFrame();
		var tfName = tf.ToNative();
		var subKey = (secId, tf);

		if (mdMsg.IsSubscribe)
		{
			if (mdMsg.From is not null)
			{
				var history = ReadCandleHistoryAsync(mdMsg, IterationInterval, () => _httpClient.ServerTime,
					(from, token) => _httpClient.GetCandles(section, symbol, tfName, (long)from.ToUnix(false), null, _maxFetch, token),
					cancellationToken);

				await foreach (var candle in history)
					await SendOutMessageAsync(candle, cancellationToken);
			}

			if (!mdMsg.IsHistoryOnly())
			{
				_candleTransactions.Add(subKey, transId);
				_pusherClient.SubscribeCandles(section, symbol, tfName);
			}

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
		{
			_candleTransactions.Remove(subKey);
			_pusherClient.UnSubscribeCandles(section, symbol, tfName);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnOrderLogSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var secId = mdMsg.SecurityId;
		var transId = mdMsg.TransactionId;

		var (section, symbol) = secId.ToNative();

		if (!section.IsCommonFutures())
		{
			await SendSubscriptionNotSupportedAsync(transId, cancellationToken);
			return;
		}

		if (mdMsg.IsSubscribe)
		{
			if (!mdMsg.IsHistoryOnly())
				_pusherClient.SubscribeOrderLog(section, symbol);

			await SendSubscriptionResultAsync(mdMsg, cancellationToken);
		}
		else
			_pusherClient.UnSubscribeOrderLog(section, symbol);
	}

	private ValueTask SessionOnTickerChanged(BinanceSections section, Ticker ticker, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new Level1ChangeMessage
		{
			SecurityId = ticker.Symbol.ToStockSharp(section),
			ServerTime = ticker.EventTime == default ? CurrentTime : ticker.EventTime,
		}
		.TryAdd(Level1Fields.Change, (decimal?)ticker.PriceChange)
		.TryAdd(Level1Fields.OpenPrice, (decimal?)ticker.Open)
		.TryAdd(Level1Fields.HighPrice, (decimal?)ticker.High)
		.TryAdd(Level1Fields.LowPrice, (decimal?)ticker.Low)
		.TryAdd(Level1Fields.VWAP, (decimal?)ticker.VWAP)
		.TryAdd(Level1Fields.TradesCount, ticker.TradesCount)
		.TryAdd(Level1Fields.LastTradeId, ticker.LastTradeId)
		.TryAdd(Level1Fields.LastTradePrice, (decimal?)ticker.CurrClose)
		.TryAdd(Level1Fields.LastTradeVolume, (decimal?)ticker.CloseQuantity)
		.TryAdd(Level1Fields.BestBidPrice, (decimal?)ticker.BestBidPrice)
		.TryAdd(Level1Fields.BestBidVolume, (decimal?)ticker.BestBidQuantity)
		.TryAdd(Level1Fields.BestAskPrice, (decimal?)ticker.BestAskPrice)
		.TryAdd(Level1Fields.BestAskVolume, (decimal?)ticker.BestAskQuantity)
		.TryAdd(Level1Fields.Volume, (decimal?)ticker.AssetVolume), cancellationToken);
	}

	private ValueTask SessionOnNewTrade(BinanceSections section, Trade trade, CancellationToken cancellationToken)
	{
		if (section != BinanceSections.Spot && !trade.Source.EqualsIgnoreCase("MARKET"))
		{
			this.AddVerboseLog("ignore tick src='{0}'", trade.Source);
			return default;
		}

		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.Ticks,
			SecurityId = trade.Symbol.ToStockSharp(section),
			TradeId = trade.Id,
			TradePrice = (decimal)trade.Price,
			TradeVolume = (decimal)trade.Quantity,
			ServerTime = trade.Time,
			OriginSide = trade.IsMarketMaker ? Sides.Sell : Sides.Buy,
			OrderBuyId = trade.Buyer.DefaultAsNull(),
			OrderSellId = trade.Seller.DefaultAsNull(),
		}, cancellationToken);
	}

	private bool? TryAdvance(DepthInfo info, OrderBook book)
	{
		var step = info.Sequence.TryAdvance(book.FirstUpdateId, book.LastUpdateId, book.FutLastUpdateId);

		if (step == false)
			this.AddDebugLog($"{book.Symbol}: the book ends at {info.Sequence.LastUpdateId}, the update covers {book.FirstUpdateId}-{book.LastUpdateId}");

		return step;
	}

	// A book that could not be built is asked for again later rather than left as it was for good.
	private void Fail(DepthInfo info)
	{
		this.AddErrorLog($"{info.Symbol}: {info.State}->{DepthStates.Failed}");

		info.Increments.Clear();
		info.State = DepthStates.Failed;
		info.RetryAfter = CurrentTime + _depthRetryPause;
	}

	private void ResetMarketData()
	{
		_candleTransactions.Clear();
		_orderBooks.Clear();
		_snapshotRequests?.Writer.TryComplete();
		_snapshotRequests = null;
	}

	private bool IsActive(DepthInfo info)
		=> _orderBooks.TryGetValue((info.Section, info.Symbol), out var active) && ReferenceEquals(info, active);

	private Task StartSnapshotsThread(HttpClient httpClient, ChannelReader<DepthInfo> reader, CancellationToken cancellationToken)
	{
		return Task.Run(async () =>
		{
			try
			{
				var sleep = TimeSpan.FromSeconds(0.6);

				await foreach (var info in reader.ReadAllAsync(cancellationToken).WithEnforcedCancellation(cancellationToken))
				{
					await sleep.Delay(cancellationToken);

					const int maxError = 10;

					for (var i = 0; i < maxError && IsActive(info); i++)
					{
						try
						{
							var section = info.Section;

							var depth = await httpClient.GetDepth(section, info.Symbol, 1000, cancellationToken);

							if (!IsActive(info))
								break;

							await SendOutMessageAsync(new QuoteChangeMessage
							{
								SecurityId = info.Symbol.ToStockSharp(section),
								Bids = depth.Bids?.Select(e => e.ToChange()).ToArray() ?? [],
								Asks = depth.Asks?.Select(e => e.ToChange()).ToArray() ?? [],
								State = QuoteChangeStates.SnapshotComplete,
								ServerTime = CurrentTime,
								SeqNum = depth.LastUpdateId,
							}, cancellationToken);

							using (await info.Sync.LockAsync(cancellationToken))
							{
								info.ErrorCount = 0;
								info.Sequence.Reset(depth.LastUpdateId);

								info.Increments.Sort((b1, b2) => b1.FirstUpdateId.CompareTo(b2.FirstUpdateId));

								var gap = false;

								while (!gap && info.Increments.Count > 0)
								{
									var increment = info.Increments[0];

									switch (TryAdvance(info, increment))
									{
										case true:
											await ProcessIncrementBook(section, increment, cancellationToken);
											info.Increments.RemoveAt(0);
											continue;
										case null:
											// what the snapshot already holds
											info.Increments.RemoveAt(0);
											continue;
										default:
											gap = true;
											break;
									}
								}

								if (!gap)
								{
									this.AddInfoLog($"{info.Symbol}: {info.State}->{DepthStates.Incremental}");
									info.State = DepthStates.Incremental;
									break;
								}

								if (i == (maxError - 1))
								{
									this.AddErrorLog($"Depth {info.Symbol} max attempts.");
									Fail(info);
									break;
								}
							}

							// The snapshot ends before the updates kept for it begin: a later one is asked for.
							await sleep.Delay(cancellationToken);
						}
						catch (Exception ex)
						{
							if (cancellationToken.IsCancellationRequested || !IsActive(info))
								break;

							this.AddErrorLog(ex);

							using (await info.Sync.LockAsync(cancellationToken))
							{
								info.ErrorCount++;

								if (info.ErrorCount >= maxError)
								{
									this.AddErrorLog($"Depth {info.Symbol} max errors.");
									Fail(info);
									break;
								}
							}

							await sleep.Delay(cancellationToken);
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (!cancellationToken.IsCancellationRequested)
					await SendOutErrorAsync(ex, cancellationToken);
			}
		}, cancellationToken);
	}

	private async ValueTask SessionOnOrderBookChanged(BinanceSections section, OrderBook book, CancellationToken cancellationToken)
	{
		// Subscriptions are batched. A socket may still deliver updates after unsubscribe.
		if (!_orderBooks.TryGetValue((section, book.Symbol.ToUpperInvariant()), out var info))
			return;

		void ToSnapshot(bool isWarning)
		{
			if (isWarning)
				this.AddWarningLog($"{book.Symbol}: {info.State}->{DepthStates.Snapshot}");
			else
				this.AddInfoLog($"{book.Symbol}: {info.State}->{DepthStates.Snapshot}");

			info.State = DepthStates.Snapshot;
			info.Increments.Add(book);

			info.Requests.TryWrite(info);
		}

		using (await info.Sync.LockAsync(cancellationToken))
		{
			if (!IsActive(info))
				return;

			switch (info.State)
			{
				case DepthStates.None:
					ToSnapshot(false);
					return;
				case DepthStates.Snapshot:
					info.Increments.Add(book);
					return;
				case DepthStates.Incremental:
					break;
				case DepthStates.Failed:
					if (CurrentTime < info.RetryAfter)
						return;

					ToSnapshot(true);
					return;
				default:
					throw new InvalidOperationException(info.State.To<string>());
			}

			switch (TryAdvance(info, book))
			{
				case null:
					return;
				case false:
					// Updates between the book and this one never came, most of them removals of levels: carried
					// on, the book would keep those levels for good.
					ToSnapshot(true);
					return;
			}
		}

		await ProcessIncrementBook(section, book, cancellationToken);
	}

	private ValueTask ProcessIncrementBook(BinanceSections section, OrderBook book, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new QuoteChangeMessage
		{
			SecurityId = book.Symbol.ToStockSharp(section),
			Bids = book.Bids?.Select(e => e.ToChange()).ToArray() ?? [],
			Asks = book.Asks?.Select(e => e.ToChange()).ToArray() ?? [],
			State = QuoteChangeStates.Increment,
			ServerTime = book.EventTime,
			SeqNum = book.FutLastUpdateId ?? book.LastUpdateId,
		}, cancellationToken);
	}

	private ValueTask SessionOnNewCandle(BinanceSections section, Ohlc ohlc, CancellationToken cancellationToken)
	{
		var secId = ohlc.Symbol.ToStockSharp(section);
		var candle = ohlc.Candle;
		var tf = candle.Interval.ToTimeFrame();

		return SendOutMessageAsync(new TimeFrameCandleMessage
		{
			SecurityId = secId,
			TypedArg = tf,
			OpenPrice = candle.Open,
			ClosePrice = candle.Close,
			HighPrice = candle.High,
			LowPrice = candle.Low,
			TotalVolume = candle.AssetVolume,
			BuyVolume = candle.TakerBuyAssetVolume,
			SellVolume = candle.AssetVolume - candle.TakerBuyAssetVolume,
			OpenTime = candle.StartTime,
			State = candle.IsFormed ? CandleStates.Finished : CandleStates.Active,
			TotalTicks = candle.TradesCount,
			OriginalTransactionId = _candleTransactions.TryGetValue((secId, tf)),
			SeqNum = candle.LastTradeId,
		}, cancellationToken);
	}

	private ValueTask SessionOnNewOrderLog(BinanceSections section, FutOrderLog ol, CancellationToken cancellationToken)
	{
		var order = ol.Order;

		return SendOutMessageAsync(new ExecutionMessage
		{
			DataTypeEx = DataType.OrderLog,
			ServerTime = order.TradeTime ?? ol.EventTime,
			SecurityId = order.Symbol.ToStockSharp(section),
			Side = order.Side.ToSide(),
			OrderPrice = (decimal)order.Price,
			OrderType = order.Type.ToOrderType(out var postOnly, out _),
			OrderState = order.Status.ToOrderState(),
			OrderVolume = (decimal?)(order.LastTradeSize ?? order.Quantity),
			Balance = (decimal?)(order.Quantity - order.AccumFilled),
			TimeInForce = order.Tif.ToTimeInForce(out var postOnly2),
			PostOnly = postOnly ?? postOnly2,
			AveragePrice = (decimal?)order.AveragePrice,
		}, cancellationToken);
	}
}
