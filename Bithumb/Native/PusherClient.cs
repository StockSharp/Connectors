namespace StockSharp.Bithumb.Native;

class PusherClient : BaseLogReceiver
{
	private const string _ticker = "ticker";
	private const string _trade = "trade";
	private const string _orderBook = "orderbook";

	private const int _codesPerSession = 250;

	private sealed class Session
	{
		public WebSocketClient Client;
		public (string Type, string Symbol)[] Codes = [];
	}

	private readonly List<Session> _sessions = [];
	private readonly string _endpoint;
	private readonly int _attemptsCount;
	private readonly WorkingTime _workingTime;
	private readonly SemaphoreSlim _subscriptionLock = new(1, 1);
	private readonly HashSet<string> _tickers = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _trades = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _orderBooks = new(StringComparer.OrdinalIgnoreCase);

	public event Func<Ticker, CancellationToken, ValueTask> TickerChanged;
	public event Func<Transaction, CancellationToken, ValueTask> NewTrade;
	public event Func<OrderBook, CancellationToken, ValueTask> OrderBookChanged;
	public event Func<Exception, CancellationToken, ValueTask> Error;
	public event Func<ConnectionStates, CancellationToken, ValueTask> StateChanged;

	public override string Name => nameof(Bithumb) + "_" + nameof(PusherClient);

	public PusherClient(string endpoint, int attemptsCount, WorkingTime workingTime)
	{
		var uri = new Uri(endpoint.ThrowIfEmpty(nameof(endpoint)), UriKind.Absolute);

		if (!uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("Bithumb WebSocket endpoint must use WSS.", nameof(endpoint));

		_endpoint = uri.ToString();
		_attemptsCount = attemptsCount;
		_workingTime = workingTime ?? throw new ArgumentNullException(nameof(workingTime));
		_sessions.Add(CreateSession(true));
	}

	private Session CreateSession(bool primary)
	{
		var session = new Session();
		session.Client = new(
			_endpoint,
			async (state, token) =>
			{
				if (state is ConnectionStates.Connected or ConnectionStates.Restored && session.Codes.Length > 0)
					await SendSubscriptionsAsync(session.Client, session.Codes, 0, token);

				if ((primary || state is ConnectionStates.Failed or ConnectionStates.Restored) && StateChanged is { } handler)
					await handler.InvokeAsync(state, token);
			},
			(error, token) =>
			{
				this.AddErrorLog(error);
				if (Error is { } handler)
					return handler.InvokeAsync(error, token);
				return default;
			},
			OnProcess,
			(s, a) => this.AddInfoLog(s, a),
			(s, a) => this.AddErrorLog(s, a),
			(s, a) => this.AddVerboseLog(s, a))
		{
			ReconnectAttempts = _attemptsCount,
			WorkingTime = _workingTime,
			DisableAutoResend = true,
		};
		return session;
	}

	public ValueTask ConnectAsync(CancellationToken cancellationToken)
	{
		this.AddInfoLog(LocalizedStrings.Connecting);
		return _sessions[0].Client.ConnectAsync(cancellationToken);
	}

	public async ValueTask DisconnectAsync(CancellationToken cancellationToken)
	{
		this.AddInfoLog(LocalizedStrings.Disconnecting);
		await _subscriptionLock.WaitAsync(cancellationToken);
		try
		{
			for (var i = _sessions.Count - 1; i >= 0; i--)
				if (_sessions[i].Client.IsConnected)
					await _sessions[i].Client.DisconnectAsync(cancellationToken);
		}
		finally
		{
			_subscriptionLock.Release();
		}
	}

	public ValueTask SubscribeTickerAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _tickers, symbol, true, cancellationToken);

	public ValueTask UnsubscribeTickerAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _tickers, symbol, false, cancellationToken);

	public ValueTask SubscribeTransactionAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _trades, symbol, true, cancellationToken);

	public ValueTask UnsubscribeTransactionAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _trades, symbol, false, cancellationToken);

	public ValueTask SubscribeOrderBookAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _orderBooks, symbol, true, cancellationToken);

	public ValueTask UnsubscribeOrderBookAsync(long transactionId, string symbol,
		CancellationToken cancellationToken)
		=> ChangeSubscriptionAsync(transactionId, _orderBooks, symbol, false, cancellationToken);

	private async ValueTask ChangeSubscriptionAsync(long transactionId, HashSet<string> symbols,
		string symbol, bool subscribe, CancellationToken cancellationToken)
	{
		symbol.ThrowIfEmpty(nameof(symbol));

		await _subscriptionLock.WaitAsync(cancellationToken);
		try
		{
			var changed = subscribe ? symbols.Add(symbol) : symbols.Remove(symbol);

			if (!changed)
				return;

			try
			{
				await ApplySubscriptionsAsync(transactionId, cancellationToken);
			}
			catch
			{
				if (subscribe)
					symbols.Remove(symbol);
				else
					symbols.Add(symbol);

				if (!cancellationToken.IsCancellationRequested)
					await ApplySubscriptionsAsync(0, cancellationToken);
				throw;
			}
		}
		finally
		{
			_subscriptionLock.Release();
		}
	}

	internal static IEnumerable<(string Type, string Symbol)[]> Partition(
		IEnumerable<string> tickers, IEnumerable<string> trades, IEnumerable<string> books)
		=> tickers.Select(symbol => (_ticker, symbol))
			.Concat(trades.Select(symbol => (_trade, symbol)))
			.Concat(books.Select(symbol => (_orderBook, symbol)))
			.Chunk(_codesPerSession);

	private async ValueTask ApplySubscriptionsAsync(long transactionId, CancellationToken cancellationToken)
	{
		var index = 0;
		foreach (var codes in Partition(_tickers, _trades, _orderBooks))
		{
			if (index == _sessions.Count)
			{
				var extra = CreateSession(false);
				try
				{
					await extra.Client.ConnectAsync(cancellationToken);
					_sessions.Add(extra);
				}
				catch
				{
					extra.Client.Dispose();
					throw;
				}
			}

			var session = _sessions[index++];
			if (session.Codes.SequenceEqual(codes))
				continue;

			await SendSubscriptionsAsync(session.Client, codes, transactionId, cancellationToken);
			session.Codes = codes;
		}

		while (_sessions.Count > Math.Max(index, 1))
		{
			var extra = _sessions[^1];
			_sessions.RemoveAt(_sessions.Count - 1);
			extra.Client.Dispose();
		}

		// The exchange accepts replacement subscriptions, but not an empty request.
		if (index == 0 && _sessions[0].Codes.Length > 0)
		{
			var old = _sessions[0];
			var next = CreateSession(true);
			try
			{
				await next.Client.ConnectAsync(cancellationToken);
			}
			catch
			{
				next.Client.Dispose();
				throw;
			}

			_sessions[0] = next;
			old.Client.Dispose();
		}
	}

	private static ValueTask SendSubscriptionsAsync(WebSocketClient client, (string Type, string Symbol)[] codes,
		long transactionId, CancellationToken cancellationToken)
	{
		var request = new List<SocketRequestField>
		{
			new SocketTicket
			{
				Ticket = transactionId == 0 ? Guid.NewGuid().ToString("N") : transactionId.ToString(),
			},
		};

		foreach (var group in codes.GroupBy(static code => code.Type))
			request.Add(new SocketSubscription
			{
				Type = group.Key,
				Codes = [.. group.Select(static code => code.Symbol).Order(StringComparer.OrdinalIgnoreCase)],
			});

		request.Add(new SocketFormat());
		return client.SendAsync(request.ToArray(), cancellationToken, transactionId);
	}

	private async ValueTask OnProcess(WebSocketMessage message,
		CancellationToken cancellationToken)
	{
		var json = message.AsString();

		if (json.IsEmpty())
			return;

		var envelope = JsonConvert.DeserializeObject<SocketEnvelope>(json);

		if (envelope?.Error != null)
		{
			var error = new InvalidOperationException(
				$"Bithumb WebSocket error {envelope.Error.Name}: {envelope.Error.Message}.");

			if (Error is { } errorHandler)
				await errorHandler.InvokeAsync(error, cancellationToken);
			else
				this.AddErrorLog(error);

			return;
		}

		switch (envelope?.Type)
		{
			case _ticker:
				if (TickerChanged is { } tickerHandler)
					await tickerHandler.InvokeAsync(
						JsonConvert.DeserializeObject<Ticker>(json)
						?? throw new InvalidOperationException("Bithumb returned an empty ticker."),
						cancellationToken);
				break;

			case _trade:
				if (NewTrade is { } tradeHandler)
					await tradeHandler.InvokeAsync(
						JsonConvert.DeserializeObject<Transaction>(json)
						?? throw new InvalidOperationException("Bithumb returned an empty trade."),
						cancellationToken);
				break;

			case _orderBook:
				if (OrderBookChanged is { } orderBookHandler)
					await orderBookHandler.InvokeAsync(
						JsonConvert.DeserializeObject<OrderBook>(json)
						?? throw new InvalidOperationException("Bithumb returned an empty order book."),
						cancellationToken);
				break;

			default:
				this.AddErrorLog(LocalizedStrings.UnknownEvent, envelope?.Type);
				break;
		}
	}

	protected override void DisposeManaged()
	{
		foreach (var session in _sessions)
			session.Client.Dispose();
		_subscriptionLock.Dispose();
		base.DisposeManaged();
	}
}
