namespace StockSharp.Binance.Native;

using System.IO;
using System.Net.WebSockets;
using System.Text;

partial class PusherClient
{
	public async Task SubscribeSpotAccountAsync(HttpClient httpClient, CancellationToken cancellationToken,
		BinanceSections section = BinanceSections.Spot, string isolatedSymbol = null)
	{
		var key = (section, isolatedSymbol);
		SpotUserDataClient client;
		using (_authClients.EnterScope())
		{
			ObjectDisposedException.ThrowIf(IsDisposeStarted, this);
			if (_authClients.ContainsKey(key))
				throw new InvalidOperationException("The Binance account stream is already connected.");
			client = new(this, httpClient, section, isolatedSymbol);
			_authClients.Add(key, client);
		}

		try
		{
			await client.Connect(cancellationToken);
			ObjectDisposedException.ThrowIf(client.IsDisposeStarted, client);
		}
		catch
		{
			using (_authClients.EnterScope())
				if (_authClients.TryGetValue(key, out var current) && ReferenceEquals(current, client))
					_authClients.Remove(key);
			client.Dispose();
			throw;
		}
	}

	public async ValueTask RefreshMarginTokensAsync(CancellationToken cancellationToken)
	{
		foreach (var client in _authClients.CachedValues.OfType<SpotUserDataClient>())
			await client.RefreshTokenAsync(cancellationToken);
	}

	private sealed class SpotUserDataClient : AuthPusherClient
	{
		private readonly HttpClient _httpClient;
		private ClientWebSocket _socket;
		private long _requestId;
		private long _subscriptionId;

		private readonly string _isolatedSymbol;
		private DateTime _refreshAt = DateTime.MaxValue;
		private long? _pendingRenewal;
		private DateTime _renewedUntil;

		public SpotUserDataClient(PusherClient parent, HttpClient httpClient, BinanceSections section, string isolatedSymbol)
			: base(parent, section, isolatedSymbol, "ws-api/v3", GetApiOrigin((BinanceMessageAdapter)parent.Parent))
		{
			_httpClient = httpClient;
			_isolatedSymbol = isolatedSymbol;
			Socket.InitAsync += (socket, _) =>
			{
				if (IsDisposeStarted)
				{
					socket.Dispose();
					throw new ObjectDisposedException(nameof(SpotUserDataClient));
				}
				_socket = socket;
				return default;
			};
			// Complete the signed handshake before the receive loop starts on each new socket.
			Socket.PostConnect += SubscribeAsync;
		}

		private static string GetApiOrigin(BinanceMessageAdapter adapter)
		{
			if (!adapter.IsDemo)
				return "wss://ws-api.binance.com";

			// Spot Demo Trading and Spot Testnet have separate WebSocket APIs.
			return string.Equals(adapter.DemoHostRestSpot, "demo-api.binance.com", StringComparison.OrdinalIgnoreCase)
				? "wss://demo-ws-api.binance.com"
				: "wss://ws-api.testnet.binance.vision";
		}

		private async ValueTask<object> CreateRequestAsync(long id, CancellationToken cancellationToken)
		{
			if (Section == BinanceSections.Spot)
				return new
				{
					id,
					method = "userDataStream.subscribe.signature",
					@params = _httpClient.CreateSpotSubscriptionParameters(),
				};

			var (token, expiration) = await _httpClient.CreateMarginTokenAsync(_isolatedSymbol, cancellationToken);
			_refreshAt = expiration.AddMinutes(-5);
			return new
			{
				id,
				method = "userDataStream.subscribe.listenToken",
				@params = new { listenToken = token },
			};
		}

		public async ValueTask RefreshTokenAsync(CancellationToken cancellationToken)
		{
			if (Section != BinanceSections.Margin || _httpClient.ServerTime < _refreshAt || !Socket.IsConnected)
				return;

			if (_pendingRenewal != null)
			{
				_socket.Abort();
				return;
			}

			var id = Interlocked.Increment(ref _requestId);
			var request = await CreateRequestAsync(id, cancellationToken);
			_pendingRenewal = id;
			_renewedUntil = _refreshAt;
			_refreshAt = _httpClient.ServerTime.AddSeconds(15);
			try
			{
				await Socket.SendAsync(request.ToJson().UTF8(), WebSocketMessageType.Text, cancellationToken);
			}
			catch
			{
				_socket.Abort();
				throw;
			}
		}

		private async ValueTask SubscribeAsync(bool _, CancellationToken cancellationToken)
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(TimeSpan.FromSeconds(15));
			var socket = _socket;
			try
			{
				_pendingRenewal = null;
				var id = Interlocked.Increment(ref _requestId);
				var request = await CreateRequestAsync(id, timeout.Token);

				await Socket.SendAsync(request.ToJson().UTF8(), WebSocketMessageType.Text, timeout.Token);

				var earlyEvents = new List<JObject>();
				var reply = await ReadMessageAsync(socket, timeout.Token);
				while (reply["event"] is JObject)
				{
					if (earlyEvents.Count == 32)
						throw new InvalidDataException("Binance sent too many events before confirming its subscription.");
					earlyEvents.Add(reply);
					reply = await ReadMessageAsync(socket, timeout.Token);
				}

				var status = reply.Value<int?>("status");
				if (status != 200)
				{
					var code = (reply["error"] as JObject)?.Value<int?>("code");
					throw new InvalidOperationException($"Binance account subscription failed (status {status}, code {code}).");
				}
				if (reply.Value<long?>("id") != id || (reply["result"] as JObject)?.Value<long?>("subscriptionId") is not long subscriptionId || subscriptionId < 0)
					throw new InvalidDataException("Binance did not confirm the account subscription.");

				_subscriptionId = subscriptionId;
				foreach (var message in earlyEvents)
					await ProcessEventAsync(message, cancellationToken);
			}
			catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
			{
				socket.Dispose();
				throw new TimeoutException("Timed out waiting for the Binance account subscription.", ex);
			}
			catch
			{
				socket.Dispose();
				throw;
			}
		}

		private static async ValueTask<JObject> ReadMessageAsync(ClientWebSocket socket, CancellationToken cancellationToken)
		{
			using var body = new MemoryStream();
			var buffer = new byte[4096];
			ValueWebSocketReceiveResult frame;
			do
			{
				frame = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
				if (frame.MessageType != WebSocketMessageType.Text || body.Length + frame.Count > 1024 * 1024)
					throw new InvalidDataException("Binance returned an invalid subscription frame.");
				body.Write(buffer, 0, frame.Count);
			}
			while (!frame.EndOfMessage);

			return JObject.Parse(Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length));
		}

		protected override ValueTask OnParse(WebSocketMessage msg, CancellationToken cancellationToken)
			=> ProcessEventAsync(msg.AsObject<JObject>(), cancellationToken);

		private ValueTask ProcessEventAsync(JObject message, CancellationToken cancellationToken)
		{
			if (_pendingRenewal is long id && message.Value<long?>("id") == id)
			{
				_pendingRenewal = null;
				if (message.Value<int?>("status") != 200 || (message["result"] as JObject)?.Value<long?>("subscriptionId") is not long subscriptionId || subscriptionId < 0)
					_socket.Abort();
				else
				{
					_subscriptionId = subscriptionId;
					_refreshAt = _renewedUntil;
				}

				return default;
			}

			if (message["event"] is not JObject data)
				return default;

			var type = data.Value<string>("e");
			var isCurrentSubscription = message.Value<long?>("subscriptionId") == _subscriptionId;
			if (type == "serverShutdown" || (isCurrentSubscription && type == "eventStreamTerminated"))
			{
				_socket.Abort();
				return default;
			}

			return isCurrentSubscription ? ProcessAccountEventAsync(data, cancellationToken) : default;
		}
	}
}
