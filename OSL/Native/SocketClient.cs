namespace StockSharp.OSL.Native;

using Ecng.Net;

sealed class SocketClient(Func<ISocketTransport> create, Func<Exception, CancellationToken, ValueTask> error,
	SecureString key, SecureString secret) : IDisposable
{
	private sealed class Transport : ISocketTransport
	{
		private WebSocketClient _socket;

		public bool IsConnected => _socket?.IsConnected == true;

		public ValueTask ConnectAsync(string url, Func<string, CancellationToken, ValueTask> receive,
			Func<Exception, CancellationToken, ValueTask> report, CancellationToken token)
		{
			// Never log the private login frame or account data.
			_socket = new(url, (_, _) => default, report, (message, ct) => receive(message.AsString(), ct),
				(_, _) => { }, (_, _) => { }, null);
			return _socket.ConnectAsync(token);
		}

		public ValueTask SendAsync(string text, CancellationToken token) => _socket.SendAsync(text, token);

		public void Dispose() => _socket?.Dispose();
	}

	// Start listening before requesting the REST snapshot. Do not block acknowledgements
	// for the other channels while the snapshot is in flight.
	private sealed class Subscription(StreamChannel[] channels, Func<CancellationToken, ValueTask> snapshot,
		Func<StreamChannel, JArray, CancellationToken, ValueTask> process)
	{
		private readonly Lock _sync = new();
		private Queue<(StreamChannel Channel, JArray Data)> _pending = new();

		public StreamChannel[] Channels => channels;

		public void Pause()
		{
			using (_sync.EnterScope())
				_pending = new();
		}

		public ValueTask ReceiveAsync(StreamChannel channel, JArray data, CancellationToken token)
		{
			using (_sync.EnterScope())
			{
				if (_pending != null)
				{
					_pending.Enqueue((channel, data));
					return default;
				}
			}

			return process(channel, data, token);
		}

		public async ValueTask StartAsync(CancellationToken token)
		{
			await snapshot(token);

			while (true)
			{
				(StreamChannel Channel, JArray Data) item;
				using (_sync.EnterScope())
				{
					if (!_pending.TryDequeue(out item))
					{
						_pending = null;
						return;
					}
				}

				await process(item.Channel, item.Data, token);
			}
		}
	}

	private readonly ConcurrentDictionary<long, Subscription> _subscriptions = new();
	private readonly SemaphoreSlim _commands = new(1, 1);
	private ISocketTransport _socket;
	private long _lastReceived;
	private long _lastPing;
	private TaskCompletionSource _reply;
	private HashSet<StreamChannel> _waiting;
	private volatile bool _disposed;

	private IEnumerable<StreamChannel> Channels => _subscriptions.Values.SelectMany(s => s.Channels).Distinct();

	private string Login()
	{
		var timestamp = ((long)DateTime.UtcNow.ToUnix(false)).ToString(CultureInfo.InvariantCulture);
		// WebSocket uses the UTF-8 secret directly. REST takes a Base64-decoded key.
		var bytes = Encoding.UTF8.GetBytes(secret.UnSecure());
		try
		{
			var sign = Convert.ToBase64String(HMACSHA256.HashData(bytes, Encoding.UTF8.GetBytes($"{timestamp}GET/user/verify")));
			return JsonConvert.SerializeObject(new { op = "login", args = new[] { new { apiKey = key.UnSecure(), timestamp, sign } } });
		}
		finally
		{
			CryptographicOperations.ZeroMemory(bytes);
		}
	}

	private async ValueTask RequestAsync(StreamChannel[] channels, CancellationToken token)
	{
		if (channels is { Length: 0 })
			return;

		var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_waiting = channels?.ToHashSet();
		_reply = reply;
		try
		{
			await _socket.SendAsync(channels == null ? Login() : StreamChannel.Command(channels, true), token);
			await reply.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
		}
		finally
		{
			_reply = null;
		}
	}

	private async ValueTask ReceiveAsync(string text, CancellationToken token)
	{
		Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
		if (text == "pong")
			return;

		var message = JObject.Parse(text);
		var op = (string)message["event"];
		var reply = _reply;
		if (op == "error" || (string)message["code"] is string code && code != "0")
		{
			var failure = new InvalidOperationException($"OSL HK WebSocket error {message["code"]}.");
			if (reply?.TrySetException(failure) != true)
				await error(failure, token);

			return;
		}

		if (op == "login")
		{
			if (_waiting == null && (string)message["code"] == "0")
				reply?.TrySetResult();

			return;
		}

		if (message["arg"] is not JObject arg || (string)arg["instType"] != "SPOT")
			return;

		var channel = StreamChannel.Parse(arg);
		if (op == "subscribe")
		{
			if (reply != null && _waiting?.Remove(channel) == true && _waiting.Count == 0)
				reply.TrySetResult();

			return;
		}

		if (message["data"] is not JArray rows)
			return;

		foreach (var subscription in _subscriptions.Values)
		{
			if (subscription.Channels.Contains(channel))
				await subscription.ReceiveAsync(channel, rows, token);
		}
	}

	private void Close()
	{
		Interlocked.Exchange(ref _socket, null)?.Dispose();
		_reply?.TrySetCanceled();
	}

	private async ValueTask EnsureConnectedAsync(CancellationToken token)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_socket?.IsConnected == true && Environment.TickCount64 - Interlocked.Read(ref _lastReceived) < 60000)
			return;

		Close();
		foreach (var subscription in _subscriptions.Values)
			subscription.Pause();

		var socket = _socket = create?.Invoke() ?? new Transport();
		ObjectDisposedException.ThrowIf(_disposed, this);
		var path = key == null ? "public" : "private";
		await socket.ConnectAsync($"wss://stream-hk.osl.com/ws/v5/{path}",
			(text, ct) => _socket == socket ? ReceiveAsync(text, ct) : default, error, token);
		ObjectDisposedException.ThrowIf(_disposed, this);

		_lastPing = _lastReceived = Environment.TickCount64;
		if (key != null)
			await RequestAsync(null, token);

		await RequestAsync([.. Channels], token);
		foreach (var subscription in _subscriptions.Values)
			await subscription.StartAsync(token);
	}

	public async ValueTask SubscribeAsync(long id, StreamChannel[] channels, Func<CancellationToken, ValueTask> snapshot,
		Func<StreamChannel, JArray, CancellationToken, ValueTask> process, CancellationToken token)
	{
		await _commands.WaitAsync(token);
		try
		{
			await EnsureConnectedAsync(token);
			var added = channels.Except(Channels).ToArray();
			var subscription = new Subscription(channels, snapshot, process);
			if (!_subscriptions.TryAdd(id, subscription))
				throw new InvalidOperationException($"Duplicate OSL subscription {id}.");

			try
			{
				await RequestAsync(added, token);
				await subscription.StartAsync(token);
			}
			catch
			{
				_subscriptions.TryRemove(id, out _);
				throw;
			}
		}
		catch
		{
			Close();
			throw;
		}
		finally
		{
			_commands.Release();
		}
	}

	public async ValueTask UnsubscribeAsync(long id, CancellationToken token)
	{
		await _commands.WaitAsync(token);
		try
		{
			if (!_subscriptions.TryRemove(id, out var subscription) || _socket?.IsConnected != true)
				return;

			var removed = subscription.Channels.Except(Channels).ToArray();
			if (removed.Length > 0)
				await _socket.SendAsync(StreamChannel.Command(removed, false), token);
		}
		finally
		{
			if (_subscriptions.IsEmpty)
				Close();

			_commands.Release();
		}
	}

	public async ValueTask HeartbeatAsync(CancellationToken token)
	{
		if (_subscriptions.IsEmpty || !await _commands.WaitAsync(0, token))
			return;

		try
		{
			await EnsureConnectedAsync(token);
			if (Environment.TickCount64 - _lastPing >= 25000)
			{
				await _socket.SendAsync("ping", token);
				_lastPing = Environment.TickCount64;
			}
		}
		catch
		{
			Close();
			throw;
		}
		finally
		{
			_commands.Release();
		}
	}

	public void Dispose()
	{
		_disposed = true;
		_subscriptions.Clear();
		Close();
	}
}
