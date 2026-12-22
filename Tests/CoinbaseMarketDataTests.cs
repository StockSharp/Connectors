namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.Coinbase;
using StockSharp.Coinbase.Native;
using StockSharp.Coinbase.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Coinbase Advanced Trade publishes market data without credentials.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class CoinbaseMarketDataTests : LiveMarketDataTestBase
{
	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CoinbaseMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	/// <remarks>Use a liquid product with a smaller initial book snapshot.</remarks>
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "SOL-USD",
		BoardCode = BoardCodes.Coinbase,
	};

	/// <summary>Checks heartbeat delivery and replay of the original ticker after the server disconnects.</summary>
	[TestMethod]
	[Timeout(20000, CooperativeCancellation = true)]
	public async Task HeartbeatsStartBeforeSubscriptionsAndReturnAfterReconnect()
	{
		using var server = new WebSocketTestServer();
		using var auth = new Authenticator(false, null, null, null);
		using var client = new SocketClient(server.Endpoint, auth, 1, new());
		var timeout = TimeSpan.FromSeconds(5);
		var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.HeartbeatReceived += (_, _) =>
		{
			received.TrySetResult();
			return default;
		};

		var connect = client.Connect(CancellationToken);
		using var first = await server.AcceptAsync(CancellationToken);
		await connect;
		await client.SubscribeTicker(1, TestSecurityId.SecurityCode, CancellationToken);

		async Task CheckSubscriptions(WebSocket peer)
		{
			var request = await WebSocketTestServer.ReadRequestAsync(peer, CancellationToken).WaitAsync(timeout, CancellationToken);
			AreEqual("subscribe", (string)request["type"]);
			AreEqual("heartbeats", (string)request["channel"]);
			request = await WebSocketTestServer.ReadRequestAsync(peer, CancellationToken).WaitAsync(timeout, CancellationToken);
			AreEqual("ticker", (string)request["channel"]);
			AreEqual(TestSecurityId.SecurityCode, (string)request["product_ids"][0]);
		}

		await CheckSubscriptions(first);
		await first.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "restart", CancellationToken);
		using var second = await server.AcceptAsync(CancellationToken).WaitAsync(timeout, CancellationToken);
		await CheckSubscriptions(second);
		await WebSocketTestServer.SendTextAsync(second, """
			{"channel":"heartbeats","events":[{"heartbeat_counter":"1"}]}
			""", CancellationToken);
		await received.Task.WaitAsync(timeout, CancellationToken);
	}

	/// <summary>Checks a live connection with only heartbeats during Coinbase's idle timeout.</summary>
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(150000, CooperativeCancellation = true)]
	public async Task QuietSessionStillReceivesMarketDataAfterNinetySeconds()
	{
		using var adapter = new CoinbaseMessageAdapter(new IncrementalIdGenerator());
		using var auth = new Authenticator(false, null, null, null);
		using var client = new SocketClient(adapter.WebSocketEndpoint, auth, 0, adapter.ReConnectionSettings.WorkingTime);
		await client.Connect(CancellationToken);
		await TimeSpan.FromSeconds(92).Delay(CancellationToken);

		var heartbeat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.HeartbeatReceived += (_, _) =>
		{
			heartbeat.TrySetResult();
			return default;
		};
		await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);

		var tick = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		client.TickerReceived += (ticker, _) =>
		{
			tick.TrySetResult(ticker.Product);
			return default;
		};
		await client.SubscribeTicker(1, TestSecurityId.SecurityCode, CancellationToken);
		AreEqual(TestSecurityId.SecurityCode, await tick.Task.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken));
	}

	/// <summary>Checks gaps, repeated boundary candles and a partial final window.</summary>
	/// <param name="firstMinute">Minute of the first bar, optionally at the window boundary.</param>
	/// <param name="limited">Whether to stop at the first bar.</param>
	[TestMethod]
	[DataRow(2, false)]
	[DataRow(2, true)]
	[DataRow(200, false)]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task SparseCandleHistoryRespectsWindowsAndCount(int firstMinute, bool limited)
	{
		var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		string Candle(int minute) => $$"""{"start":"{{(long)start.AddMinutes(minute).ToUnix()}}","open":"10","close":"11","low":"9","high":"12","volume":"5"}""";
		var page = 0;
		await using var rest = new HistoryHttpServer(() => ++page switch
		{
			1 => $$"""{"candles":[{{Candle(firstMinute)}}]}""",
			2 when firstMinute == 200 => $$"""{"candles":[{{Candle(200)}}]}""",
			2 => """{"candles":[]}""",
			3 when firstMinute == 200 => $$"""{"candles":[{{Candle(402)}},{{Candle(402)}}]}""",
			3 => $$"""{"candles":[{{Candle(402)}}]}""",
			_ => """{"candles":[]}""",
		}, CancellationToken);
		using var server = new WebSocketTestServer();
		var adapter = new CoinbaseMessageAdapter(new IncrementalIdGenerator())
		{
			RestEndpoint = rest.Address.AbsoluteUri, WebSocketEndpoint = server.Endpoint,
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		var connect = harness.ConnectAsync(ConnectTimeout, CancellationToken);
		using var peer = await server.AcceptAsync(CancellationToken);
		await connect;

		var candles = new List<DateTime>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is TimeFrameCandleMessage candle)
				candles.Add(candle.OpenTime);
			return default;
		};

		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			IsSubscribe = true, TransactionId = 12, SecurityId = TestSecurityId,
			DataType2 = TimeSpan.FromMinutes(1).TimeFrame(), From = start, To = start.AddMinutes(405),
			Count = limited ? 1 : null,
		}, CancellationToken);

		AreEqual(limited ? 1 : 3, page);
		AreEqual(limited ? 1 : 2, candles.Count);
		AreEqual(start.AddMinutes(firstMinute), candles[0]);
		if (!limited)
		{
			AreEqual(start.AddMinutes(402), candles[1]);
			IsTrue(rest.RequestTarget.Contains($"start={(long)start.AddMinutes(400).ToUnix()}", StringComparison.Ordinal));
			IsTrue(rest.RequestTarget.Contains($"end={(long)start.AddMinutes(405).ToUnix()}", StringComparison.Ordinal));
		}
	}

	[TestMethod]
	public void TickerUsesLastSizeInsteadOfPriceOrDailyVolume()
	{
		var ticker = JsonConvert.DeserializeObject<Ticker>("""{"product_id":"SOL-USD","price":"123.45","last_size":"0.015","volume_24h":"1234.5"}""");
		var message = CoinbaseMessageAdapter.ToLevel1(ticker, DateTime.UtcNow);
		AreEqual(123.45m, message.TryGetDecimal(Level1Fields.LastTradePrice));
		AreEqual(0.015m, message.TryGetDecimal(Level1Fields.LastTradeVolume));
		AreEqual(1234.5m, message.TryGetDecimal(Level1Fields.Volume));
	}

	[TestMethod]
	public void TickerWithoutLastSizeLeavesVolumeUnchanged()
	{
		var ticker = JsonConvert.DeserializeObject<Ticker>("""{"product_id":"SOL-USD","price":"123.45"}""");
		var message = CoinbaseMessageAdapter.ToLevel1(ticker, DateTime.UtcNow);
		IsFalse(message.Changes.ContainsKey(Level1Fields.LastTradeVolume));
	}
}
