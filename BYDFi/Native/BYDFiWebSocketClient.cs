namespace StockSharp.BYDFi.Native;

sealed class BYDFiWebSocketClient : BaseLogReceiver
{
	private const int _maximumMessageBytes = 2 * 1024 * 1024;
	private readonly string _endpoint;
	private readonly WorkingTime _workingTime;
	private readonly int _reconnectAttempts;
	private readonly SemaphoreSlim _transition = new(1, 1);
	private HashSet<BYDFiStream> _streams = [];
	private DateTime _nextPing;
	private readonly JsonSerializerSettings _jsonSettings = new()
	{
		DateParseHandling = DateParseHandling.None,
		FloatParseHandling = FloatParseHandling.Decimal,
		NullValueHandling = NullValueHandling.Ignore,
		Formatting = Formatting.None,
		Culture = CultureInfo.InvariantCulture,
	};
	private WebSocketClient _client;

	public BYDFiWebSocketClient(string endpoint, WorkingTime workingTime,
		int reconnectAttempts)
	{
		_endpoint = ValidateEndpoint(endpoint);
		_workingTime = workingTime ?? throw new ArgumentNullException(
			nameof(workingTime));
		_reconnectAttempts = reconnectAttempts;
	}

	public override string Name => "BYDFi_WebSocket";

	public event Func<BYDFiTicker, CancellationToken, ValueTask>
		TickerReceived;
	public event Func<BYDFiOrderBook, CancellationToken, ValueTask>
		DepthReceived;
	public event Func<BYDFiKline, CancellationToken, ValueTask>
		KlineReceived;
	public event Func<Exception, CancellationToken, ValueTask> Error;
	public event Func<ConnectionStates, CancellationToken, ValueTask>
		StateChanged;

	protected override void DisposeManaged()
	{
		_client?.Dispose();
		_client = null;
		_transition.Dispose();
		base.DisposeManaged();
	}

	public async ValueTask SetStreamsAsync(HashSet<BYDFiStream> desired, CancellationToken cancellationToken)
	{
		await _transition.WaitAsync(cancellationToken);
		try
		{
			if (_streams.SetEquals(desired) && _client is not null)
				return;
			try
			{
				if (desired.Count == 0)
					await DisposeClientAsync(cancellationToken);
				else
				{
					if (_client is null)
					{
						_client = CreateClient(_endpoint);
						await _client.ConnectAsync(cancellationToken);
					}

					foreach (var stream in _streams.Except(desired))
						await _client.SendAsync(stream.Request(false), cancellationToken);
					foreach (var stream in desired.Except(_streams))
						await _client.SendAsync(stream.Request(true), cancellationToken);
				}

				_streams = desired;
			}
			catch
			{
				_streams = [];
				await DisposeClientAsync(CancellationToken.None);
				throw;
			}
		}
		finally
		{
			_transition.Release();
		}
	}

	public async ValueTask PingAsync(DateTime now, CancellationToken cancellationToken)
	{
		if (now < _nextPing || _client is not { IsConnected: true } client)
			return;

		_nextPing = now.AddSeconds(15);
		await client.SendAsync(new { method = "ping" }, cancellationToken);
	}

	public async ValueTask DisconnectAsync(
		CancellationToken cancellationToken)
	{
		await _transition.WaitAsync(cancellationToken);
		try
		{
			_streams = [];
			await DisposeClientAsync(cancellationToken);
		}
		finally
		{
			_transition.Release();
		}
	}

	private WebSocketClient CreateClient(string endpoint)
	{
		WebSocketClient client = null;
		client = new WebSocketClient(endpoint,
			(state, token) => OnStateChangedAsync(state, token),
			(error, token) => RaiseErrorAsync(error, token),
			(socket, message, token) => OnProcessAsync(message, token),
			(format, args) => this.AddInfoLog(format, args),
			(format, args) => this.AddErrorLog(format, args),
			(format, args) => this.AddVerboseLog(format, args))
		{
			ReconnectAttempts = _reconnectAttempts,
			WorkingTime = _workingTime,
			DisableAutoResend = true,
			Indent = false,
			SendSettings = _jsonSettings,
		};
		client.InitAsync += (socket, _) =>
		{
			socket.Options.SetRequestHeader(
			"User-Agent", "StockSharp-BYDFi-Connector/1.0");
			return default;
		};
		return client;
	}

	private async ValueTask DisposeClientAsync(
		CancellationToken cancellationToken)
	{
		var client = _client;
		_client = null;
		if (client is null)
			return;
		try
		{
			if (client.IsConnected)
				await client.DisconnectAsync(cancellationToken);
		}
		finally
		{
			client.Dispose();
		}
	}

	private async ValueTask OnStateChangedAsync(ConnectionStates state,
		CancellationToken cancellationToken)
	{
		if (state == ConnectionStates.Restored && _client is { } client)
			foreach (var stream in _streams)
				await client.SendAsync(stream.Request(true), cancellationToken);

		if (StateChanged is { } handler)
			await handler.InvokeAsync(state, cancellationToken);
	}

	private async ValueTask OnProcessAsync(WebSocketMessage message,
		CancellationToken cancellationToken)
	{
		var payload = message.AsString();
		if (payload.IsEmpty())
			return;
		if (Encoding.UTF8.GetByteCount(payload) > _maximumMessageBytes)
		{
			await RaiseErrorAsync(new InvalidDataException(
				"BYDFi WebSocket message exceeds the 2 MiB limit."),
				cancellationToken);
			return;
		}
		try
		{
			var envelope = Deserialize<BYDFiWsEnvelope>(payload);
			switch (envelope.Channel)
			{
				case "push.ticker" when TickerReceived is { } tickerHandler:
					await tickerHandler.InvokeAsync(envelope.Data.ToObject<BYDFiTicker>(), cancellationToken);
					break;
				case "push.depth.full" when DepthReceived is { } depthHandler:
					var book = envelope.Data.ToObject<BYDFiOrderBook>();
					book.Symbol = envelope.Symbol;
					book.EventTime = envelope.Ts;
					await depthHandler.InvokeAsync(book, cancellationToken);
					break;
				case "push.kline" when KlineReceived is { } candleHandler:
					await candleHandler.InvokeAsync(envelope.Data.ToObject<BYDFiKline>(), cancellationToken);
					break;
				case "rs.error":
					throw new InvalidDataException($"BYDFi subscription failed: {envelope.Data}");
			}
		}
		catch (Exception error)
		{
			await RaiseErrorAsync(error, cancellationToken);
		}
	}

	private TMessage Deserialize<TMessage>(string payload)
		where TMessage : class
		=> JsonConvert.DeserializeObject<TMessage>(payload, _jsonSettings)
			?? throw new InvalidDataException(
				"BYDFi WebSocket returned an empty payload.");

	private async ValueTask RaiseErrorAsync(Exception error,
		CancellationToken cancellationToken)
	{
		if (Error is { } handler)
			await handler.InvokeAsync(error, cancellationToken);
		else
			this.AddErrorLog(error);
	}

	private static string ValidateEndpoint(string value)
	{
		value = value.ThrowIfEmpty(nameof(value)).Trim().TrimEnd('/');
		if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
			!endpoint.Scheme.EqualsIgnoreCase("wss"))
			throw new ArgumentException(
				"BYDFi WebSocket endpoint must be an absolute WSS URI.",
				nameof(value));
		return endpoint.ToString().TrimEnd('/');
	}
}
