namespace StockSharp.OSL;

public partial class OSLMessageAdapter
{
	private static readonly Dictionary<TimeSpan, string> _intervals = new()
	{
		[TimeSpan.FromMinutes(1)] = "1m",
		[TimeSpan.FromMinutes(3)] = "3m",
		[TimeSpan.FromMinutes(5)] = "5m",
		[TimeSpan.FromMinutes(15)] = "15m",
		[TimeSpan.FromMinutes(30)] = "30m",
		[TimeSpan.FromHours(1)] = "1h",
		[TimeSpan.FromHours(2)] = "2h",
		[TimeSpan.FromHours(4)] = "4h",
		[TimeSpan.FromHours(6)] = "6h",
		[TimeSpan.FromHours(8)] = "8h",
		[TimeSpan.FromHours(12)] = "12h",
		[TimeSpan.FromDays(1)] = "1d",
		[TimeSpan.FromDays(3)] = "3d",
		[TimeSpan.FromDays(7)] = "1w",
	};

	private static DateTime Time(long ms) => ms.FromUnix(false);
	private static long Milliseconds(DateTime time) => (long)time.ToUniversalTime().ToUnix(false);

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var types = lookupMsg.GetSecurityTypes();
		var skip = lookupMsg.Skip ?? 0;
		var remaining = lookupMsg.Count ?? long.MaxValue;
		foreach (var pair in Symbols.Values.OrderBy(s => s.Symbol, StringComparer.Ordinal))
		{
			if (remaining <= 0)
				break;

			var security = new SecurityMessage
			{
				SecurityId = ToSecurityId(pair.Symbol),
				OriginalTransactionId = lookupMsg.TransactionId,
				Name = $"{pair.BaseAsset}/{pair.QuoteAsset}",
				ShortName = pair.Symbol,
				SecurityType = SecurityTypes.CryptoCurrency,
				PriceStep = pair.TickSize,
				VolumeStep = pair.StepSize,
				MinVolume = pair.MinQuantity,
				MaxVolume = pair.LimitMaxQuantity,
				Currency = Enum.TryParse<CurrencyTypes>(pair.QuoteAsset, true, out var currency) ? currency : null,
			};
			if (!security.IsMatch(lookupMsg, types) || skip-- > 0)
				continue;

			await SendOutMessageAsync(security, cancellationToken);
			remaining--;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	private string SnapshotSymbol(MarketDataMessage message)
	{
		if (message.From != null || message.To != null)
			throw new NotSupportedException($"OSL HK {message.DataType2} supports current snapshots only.");

		return Symbol(message.SecurityId);
	}

	/// <inheritdoc />
	protected override ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		ValueTask PublishAsync(Ticker ticker, DateTime time, decimal? bidSize, decimal? askSize, CancellationToken token)
			=> SendOutMessageAsync(new Level1ChangeMessage
			{
				SecurityId = ToSecurityId(ticker.Symbol),
				OriginalTransactionId = mdMsg.TransactionId,
				ServerTime = time,
			}
			.TryAdd(Level1Fields.BestBidPrice, ticker.Bid)
			.TryAdd(Level1Fields.BestAskPrice, ticker.Ask)
			.TryAdd(Level1Fields.BestBidVolume, bidSize)
			.TryAdd(Level1Fields.BestAskVolume, askSize)
			.TryAdd(Level1Fields.LastTradePrice, ticker.LastPrice)
			.TryAdd(Level1Fields.HighPrice, ticker.High)
			.TryAdd(Level1Fields.LowPrice, ticker.Low)
			.TryAdd(Level1Fields.Volume, ticker.BaseVolume)
			.TryAdd(Level1Fields.Turnover, ticker.QuoteVolume), token);

		async ValueTask SnapshotAsync(CancellationToken token)
		{
			var symbol = SnapshotSymbol(mdMsg);
			var tickers = await _client.GetAsync<Ticker[]>($"/api/v5/book/ticker?symbol={symbol}", token);
			await PublishAsync(tickers.Single(t => t.Symbol == symbol), CurrentTime, null, null, token);
		}

		return SubscribeAsync(mdMsg, _publicStream, () => [new(StreamChannel.Ticker, SnapshotSymbol(mdMsg))],
			mdMsg.Count != null || mdMsg.To != null ? SnapshotAsync : null, async (channel, rows, token) =>
		{
			foreach (var row in rows)
			{
				if ((string)row["instId"] != channel.Symbol)
					throw new InvalidDataException("Mismatched OSL HK ticker.");

				var ticker = new Ticker(channel.Symbol, (decimal?)row["bidPr"], (decimal?)row["askPr"], (decimal?)row["lastPr"],
					(decimal?)row["baseVolume"], (decimal?)row["quoteVolume"], (decimal?)row["high24h"], (decimal?)row["low24h"]);
				await PublishAsync(ticker, Time((long)row["ts"]), (decimal?)row["bidSz"], (decimal?)row["askSz"], token);
			}
		}, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OnMarketDepthSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		var limit = Math.Clamp(mdMsg.MaxDepth ?? 100, 1, mdMsg.Count == null ? 15 : 1000);
		var channel = limit <= 5 ? StreamChannel.Books5 : StreamChannel.Books15;
		var last = DateTime.MinValue;

		QuoteChange[] Quotes(decimal[][] levels) => [.. levels.Take(limit).Select(p => new QuoteChange(p[0], p[1]))];

		ValueTask PublishAsync(string symbol, Book book, DateTime time, CancellationToken token)
			=> SendOutMessageAsync(new QuoteChangeMessage
			{
				SecurityId = ToSecurityId(symbol),
				OriginalTransactionId = mdMsg.TransactionId,
				ServerTime = time,
				State = QuoteChangeStates.SnapshotComplete,
				Bids = Quotes(book.Bids),
				Asks = Quotes(book.Asks),
			}, token);

		return SubscribeAsync(mdMsg, _publicStream, () => [new(channel, SnapshotSymbol(mdMsg))], async token =>
		{
			var symbol = SnapshotSymbol(mdMsg);
			var book = await _client.GetAsync<Book>($"/api/v5/order/depth?symbol={symbol}&limit={limit}", token);
			if (book.Symbol != symbol)
				throw new InvalidDataException($"OSL HK returned {book.Symbol} for {symbol}.");

			last = CurrentTime;
			await PublishAsync(symbol, book, last, token);
		}, async (arg, rows, token) =>
		{
			foreach (var row in rows)
			{
				var time = Time((long)row["ts"]);
				if (time <= last)
					continue;

				await PublishAsync(arg.Symbol, row.ToObject<Book>(), time, token);
				last = time;
			}
		}, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OnTicksSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		long last = 0;

		async ValueTask PublishAsync(PublicTrade trade, CancellationToken token)
		{
			if (trade.TrdMatchId <= last)
				return;

			await SendOutMessageAsync(new ExecutionMessage
			{
				DataTypeEx = DataType.Ticks,
				OriginalTransactionId = mdMsg.TransactionId,
				SecurityId = ToSecurityId(trade.Symbol),
				TradeId = trade.TrdMatchId,
				TradePrice = trade.Price,
				TradeVolume = trade.Size,
				OriginSide = Side(trade.Side),
				ServerTime = trade.TransactTime.ToUniversalTime(),
			}, token);
			last = trade.TrdMatchId;
		}

		async ValueTask SnapshotAsync(CancellationToken token)
		{
			var symbol = SnapshotSymbol(mdMsg);
			// The v5 REST trades endpoint is private. Public snapshots use v4.
			var trades = await _client.GetAsync<PublicTrade[]>($"/api/v4/trade?symbol={symbol}&reverse=true", token);
			var limit = (int)Math.Min(trades.Length, mdMsg.Count ?? int.MaxValue);
			foreach (var trade in trades.Where(t => t.Symbol == symbol).OrderBy(t => t.TrdMatchId).TakeLast(limit))
				await PublishAsync(trade, token);
		}

		return SubscribeAsync(mdMsg, _publicStream, () => [new(StreamChannel.Trades, SnapshotSymbol(mdMsg))],
			mdMsg.Count != null || mdMsg.To != null ? SnapshotAsync : null, async (channel, rows, token) =>
		{
			foreach (var row in rows.OrderBy(r => (long)r["tradeId"]))
			{
				var trade = new PublicTrade((long)row["tradeId"], channel.Symbol, (string)row["side"],
					(decimal)row["price"], (decimal)row["size"], Time((long)row["ts"]));
				await PublishAsync(trade, token);
			}
		}, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		long? cursor = null;
		return SubscribeAsync(mdMsg, null, null, async token =>
		{
			var symbol = Symbol(mdMsg.SecurityId);
			var frame = mdMsg.GetTimeFrame();
			if (!_intervals.TryGetValue(frame, out var interval))
				throw new NotSupportedException($"Unsupported OSL HK time frame {frame}.");

			var end = Milliseconds(mdMsg.To ?? CurrentTime);
			var left = mdMsg.Count ?? long.MaxValue;
			var period = (long)frame.TotalMilliseconds;
			var start = cursor ?? (mdMsg.From is DateTime from ? Milliseconds(from) : end - period * Math.Min(left, 2));
			if (mdMsg.From == null && mdMsg.Count is > 0)
				start = Math.Max(0, end / period * period - period * Math.Min(mdMsg.IsFinishedOnly ? left : left - 1, end / period));

			while (start <= end && left > 0)
			{
				// Bound both ends. A limit on its own can return the newest rows in the range.
				var until = Math.Min(end, start + 999 * period);
				var path = $"/api/v5/kline?symbol={symbol}&interval={interval}&startTime={start}&endTime={until}&limit=1000";
				var rows = await _client.GetAsync<JArray>(path, token);
				foreach (var row in rows.OrderBy(r => (long)r[0]))
				{
					var open = (long)row[0];
					if (open < start || open > until || left <= 0)
						continue;

					var close = (long)row[6];
					var finished = close < Milliseconds(CurrentTime);
					if (finished || !mdMsg.IsFinishedOnly)
					{
						await SendOutMessageAsync(new TimeFrameCandleMessage
						{
							OriginalTransactionId = mdMsg.TransactionId,
							SecurityId = ToSecurityId(symbol),
							OpenTime = Time(open),
							CloseTime = Time(close),
							OpenPrice = (decimal)row[1],
							HighPrice = (decimal)row[2],
							LowPrice = (decimal)row[3],
							ClosePrice = (decimal)row[4],
							TotalVolume = (decimal)row[5],
							TotalPrice = (decimal)row[7],
							TypedArg = frame,
							State = finished ? CandleStates.Finished : CandleStates.Active,
						}, token);
						left--;
					}
					cursor = finished ? open + period : open;
				}

				start = until + 1;
			}
		}, null, cancellationToken);
	}
}
