namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Binance.Native;
using StockSharp.Messages;

/// <summary>Binance futures subscriptions and orders against local REST and WebSocket servers.</summary>
[TestClass]
public class BinanceFuturesTests : BaseTestClass
{
	[TestMethod]
	public void TrailingRateIsOnlyAvailableOnFuturesAndSurvivesCloning()
	{
		var stop = new BinanceOrderCondition { IsTrailing = true, CallbackRate = 0.3m };
		var trail = (ITrailingStopOrderCondition)stop.Clone();
		IsTrue(trail.IsTrailing);
		AreEqual(0.3m, trail.CallbackRate);
		IsNull(trail.GetCallbackRateRange(new SecurityId { BoardCode = BoardCodes.Binance, SecurityCode = "SOLUSDT" }));
		foreach (var board in new[] { BoardCodes.BinanceFut, BoardCodes.BinanceCoin })
		{
			var range = trail.GetCallbackRateRange(new SecurityId { BoardCode = board, SecurityCode = "SOLUSDT" });
			AreEqual(0.1m, range.Value.Min);
			AreEqual(10m, range.Value.Max);
		}
	}

	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

	private static string ServerTime() => $$"""{"serverTime":{{(long)DateTime.UtcNow.ToUnix(false)}}}""";

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task CandleSwitchAndTradesDoNotWaitForAnIdleHeartbeat()
	{
		await using var rest = new HistoryHttpServer(ServerTime, CancellationToken);
		using var depth = new WebSocketTestServer();
		using var candles = new WebSocketTestServer();
		using var trades = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			if (uri.Scheme == "https")
				return new Uri(rest.Address, uri.PathAndQuery);

			var target = uri.Query.Contains("@depth", StringComparison.Ordinal) ? depth
				: uri.Query.Contains("@trade", StringComparison.Ordinal) ? trades : candles;
			return new Uri(new Uri(target.Endpoint), uri.PathAndQuery);
		})
		{
			Sections = [BinanceSections.Futures],
			// A busy HeartbeatMessageAdapter need not send any idle TimeMessage.
			HeartbeatInterval = TimeSpan.Zero,
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(_timeout, CancellationToken);
		var reader = harness.CreateReader();

		async Task<long> Change(DataType type, long previous = 0)
		{
			var id = adapter.TransactionIdGenerator.GetNextId();
			await adapter.SendInMessageAsync(new MarketDataMessage
			{
				IsSubscribe = previous == 0,
				TransactionId = id,
				OriginalTransactionId = previous,
				DataType2 = type,
				SecurityId = new() { BoardCode = BoardCodes.BinanceFut, SecurityCode = "SOLUSDT" },
			}, CancellationToken);
			var reply = await reader.WaitAsync<SubscriptionResponseMessage>(m => m.OriginalTransactionId == id, _timeout, CancellationToken);
			IsNull(reply.Error);
			return id;
		}

		await Change(DataType.MarketDepth);
		var fiveMinutes = TimeSpan.FromMinutes(5).TimeFrame();
		var old = await Change(fiveMinutes);
		using var book = await depth.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		using var first = await candles.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await Change(fiveMinutes, old);
		var current = await Change(TimeSpan.FromMinutes(1).TimeFrame());
		await Change(DataType.Ticks);

		Uri url = null;
		using var second = await candles.AcceptAsync(CancellationToken, request => url = request.Url).WaitAsync(_timeout, CancellationToken);
		using var tape = await trades.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		AreEqual("?streams=solusdt@kline_1m", url.Query);
		await WebSocketTestServer.SendTextAsync(tape, """
			{"stream":"solusdt@trade","data":{"s":"SOLUSDT","t":17,"p":"60.17","q":"0.2","T":1798792364783,"X":"MARKET"}}
			""", CancellationToken);
		await WebSocketTestServer.SendTextAsync(second, """
			{"stream":"solusdt@kline_1m","data":{"s":"SOLUSDT","k":{"t":1798792320000,"i":"1m","o":"60.11","h":"60.17","l":"60.10","c":"60.17","v":"1.0","x":false}}}
			""", CancellationToken);
		var tick = await reader.WaitAsync<ExecutionMessage>(m => m.TradeId == 17, _timeout, CancellationToken);
		AreEqual(60.17m, tick.TradePrice);
		var bar = await reader.WaitAsync<TimeFrameCandleMessage>(m => m.OriginalTransactionId == current, _timeout, CancellationToken);
		AreEqual(60.17m, bar.ClosePrice);
		AreEqual(WebSocketState.Open, book.State);

		// A normal reconnect reuses the adapter, without an intervening ResetMessage.
		await adapter.SendInMessageAsync(new DisconnectMessage(), CancellationToken);
		await reader.WaitAsync<DisconnectMessage>(null, _timeout, CancellationToken);
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		IsNull((await reader.WaitAsync<ConnectMessage>(null, _timeout, CancellationToken)).Error);
		var resumed = await Change(TimeSpan.FromMinutes(1).TimeFrame());
		using var third = await candles.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await WebSocketTestServer.SendTextAsync(third, """
			{"stream":"solusdt@kline_1m","data":{"s":"SOLUSDT","k":{"t":1798792380000,"i":"1m","o":"60.17","h":"60.18","l":"60.15","c":"60.18","v":"1.0","x":false}}}
			""", CancellationToken);
		var next = await reader.WaitAsync<TimeFrameCandleMessage>(m => m.OriginalTransactionId == resumed, _timeout, CancellationToken);
		AreEqual(60.18m, next.ClosePrice);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task StalledSocketDoesNotBlockAnotherPeriodOrDisconnect()
	{
		using var stalled = new WebSocketTestServer();
		using var candles = new WebSocketTestServer();
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			if (uri.Query.Contains("kline_5m", StringComparison.Ordinal))
			{
				started.TrySetResult();
				return new Uri(stalled.Endpoint);
			}

			return new Uri(new Uri(candles.Endpoint), uri.PathAndQuery);
		});
		using var client = new PusherClient(adapter.ReConnectionSettings.WorkingTime) { Parent = adapter };
		client.SubscribeCandles(BinanceSections.Futures, "SOLUSDT", "5m");
		await started.Task.WaitAsync(_timeout, CancellationToken);

		client.UnSubscribeCandles(BinanceSections.Futures, "SOLUSDT", "5m");
		client.SubscribeCandles(BinanceSections.Futures, "SOLUSDT", "1m");
		Uri url = null;
		using var peer = await candles.AcceptAsync(CancellationToken, request => url = request.Url).WaitAsync(_timeout, CancellationToken);
		AreEqual("?streams=solusdt@kline_1m", url.Query);
		await client.DisconnectAllAsync(CancellationToken).AsTask().WaitAsync(_timeout, CancellationToken);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task RejectedCandleHandshakeDoesNotLoseTheRequestedStream()
	{
		await using var rejected = new HistoryHttpServer(ServerTime, CancellationToken);
		using var candles = new WebSocketTestServer();
		var attempts = 0;
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
			++attempts == 1 ? new UriBuilder(rejected.Address) { Scheme = "ws" }.Uri : new Uri(new Uri(candles.Endpoint), uri.PathAndQuery));
		adapter.ReConnectionSettings.Interval = TimeSpan.FromMilliseconds(100);
		adapter.ReConnectionSettings.ReAttemptCount = 1;
		using var client = new PusherClient(adapter.ReConnectionSettings.WorkingTime) { Parent = adapter };
		client.SubscribeCandles(BinanceSections.Futures, "SOLUSDT", "1m");
		Uri url = null;
		using var peer = await candles.AcceptAsync(CancellationToken, request => url = request.Url).WaitAsync(_timeout, CancellationToken);
		AreEqual(2, attempts);
		AreEqual("?streams=solusdt@kline_1m", url.Query);
		await client.DisconnectAllAsync(CancellationToken);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task RejectedTickerDoesNotLeaveTheDepthSocketAliveAfterDisconnect()
	{
		await using var rejected = new HistoryHttpServer(ServerTime, CancellationToken);
		using var server = new WebSocketTestServer();
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
			uri.Query.Contains("@ticker", StringComparison.Ordinal)
				? new UriBuilder(rejected.Address) { Scheme = "ws" }.Uri
				: new Uri(new Uri(server.Endpoint), uri.PathAndQuery));
		using var client = new PusherClient(adapter.ReConnectionSettings.WorkingTime) { Parent = adapter };

		adapter.ReConnectionSettings.ReAttemptCount = 0;
		var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
		client.Error += (ex, _) =>
		{
			failed.TrySetResult(ex);
			return default;
		};

		// The exchange accepts the depth socket but rejects the ticker handshake.
		client.SubscribeTicker(BinanceSections.Futures, "BTCUSDT");
		client.SubscribeOrderBook(BinanceSections.Futures, "BTCUSDT", 100);
		using var peer = await server.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		var rejection = await failed.Task.WaitAsync(_timeout, CancellationToken);
		IsTrue(rejection.GetBaseException() is WebSocketException);

		await client.DisconnectAllAsync(CancellationToken);
		var buffer = new ArraySegment<byte>(new byte[128]);
		try
		{
			var reply = await peer.ReceiveAsync(buffer, CancellationToken).WaitAsync(_timeout, CancellationToken);
			AreEqual(WebSocketMessageType.Close, reply.MessageType);
		}
		catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
		{
			// Disposing the transport also terminates the old connection.
		}

		await client.DisconnectAllAsync(CancellationToken);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task UnsubscribedDepthDoesNotRestartFromLateSocketMessages()
	{
		var reply = ServerTime();
		await using var rest = new HistoryHttpServer(() => reply, CancellationToken);
		using var server = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => uri.Scheme == "https"
			? new Uri(rest.Address, uri.PathAndQuery)
			: new Uri(new Uri(server.Endpoint), uri.PathAndQuery))
		{
			Sections = [BinanceSections.Futures],
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(_timeout, CancellationToken);

		var reader = harness.CreateReader();
		async Task<long> ChangeDepth(string code, long originalId = 0)
		{
			var id = adapter.TransactionIdGenerator.GetNextId();
			await adapter.SendInMessageAsync(new MarketDataMessage
			{
				IsSubscribe = originalId == 0,
				TransactionId = id,
				OriginalTransactionId = originalId,
				DataType2 = DataType.MarketDepth,
				SecurityId = new() { BoardCode = BoardCodes.BinanceFut, SecurityCode = code },
			}, CancellationToken);
			var response = await reader.WaitAsync<SubscriptionResponseMessage>(m => m.OriginalTransactionId == id, _timeout, CancellationToken);
			IsNull(response.Error);
			return id;
		}

		var btc = await ChangeDepth("BTCUSDT");
		await ChangeDepth("ETHUSDT");
		using var peer = await server.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await ChangeDepth("BTCUSDT", btc);

		// The combined socket still sends both symbols until the next subscription batch.
		reply = """{"lastUpdateId":10,"bids":[["1","2"]],"asks":[["2","3"]]}""";
		foreach (var code in new[] { "BTCUSDT", "ETHUSDT" })
		{
			await WebSocketTestServer.SendTextAsync(peer, $$"""
				{"stream":"{{code.ToLowerInvariant()}}@depth@0ms","data":{"e":"depthUpdate","E":1591154240950,"s":"{{code}}","U":10,"u":11,"pu":9,"b":[["1","4"]],"a":[]} }
				""", CancellationToken);
		}

		var snapshot = await reader.WaitAsync<QuoteChangeMessage>(m => m.State == QuoteChangeStates.SnapshotComplete, _timeout, CancellationToken);
		AreEqual("ETHUSDT", snapshot.SecurityId.SecurityCode);
		AreEqual(10L, snapshot.SeqNum);
	}

	/// <summary>Each futures socket must discard the other market's copy of a merged event.</summary>
	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task MergedFuturesStreamsDeliverEachEventOnceOnItsOwnBoard()
	{
		await using var rest = new HistoryHttpServer(ServerTime, CancellationToken);
		using var server = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => uri.Scheme == "https"
			? new Uri(rest.Address, uri.PathAndQuery)
			: new Uri(new Uri(server.Endpoint), uri.Host + uri.PathAndQuery))
		{
			Sections = [BinanceSections.Futures, BinanceSections.FuturesCoin],
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(_timeout, CancellationToken);

		foreach (var board in new[] { BoardCodes.BinanceFut, BoardCodes.BinanceCoin })
		foreach (var type in new[] { DataType.Level1, DataType.OrderLog })
		{
			for (var i = 1; i <= 21; i++)
			{
				await adapter.SendInMessageAsync(new MarketDataMessage
				{
					IsSubscribe = true,
					TransactionId = adapter.TransactionIdGenerator.GetNextId(),
					DataType2 = type,
					SecurityId = new() { BoardCode = board, SecurityCode = $"PAIR{i}" },
				}, CancellationToken);
			}
		}

		var reader = harness.CreateReader();
		var streams = new HashSet<(int Market, string Stream)>();
		static bool IsData(Message message) => message is Level1ChangeMessage || message is ExecutionMessage execution && execution.DataTypeEx == DataType.OrderLog;

		for (var i = 0; i < 6; i++)
		{
			Uri url = null;
			using var peer = await server.AcceptAsync(CancellationToken, request => url = request.Url).WaitAsync(_timeout, CancellationToken);
			var market = url.Segments[1] switch
			{
				"fstream.binance.com/" => 1,
				"dstream.binance.com/" => 2,
				_ => throw new InvalidOperationException(url.ToString()),
			};
			var board = market == 1 ? BoardCodes.BinanceFut : BoardCodes.BinanceCoin;
			var stream = url.Query["?streams=".Length..];
			IsTrue(streams.Add((market, stream)));

			// Deliver the foreign copy first, then the expected one as a barrier on this socket.
			var other = 3 - market;
			Task Send(string data) => WebSocketTestServer.SendTextAsync(peer, $$"""{"stream":"{{stream}}","data":{{data}} }""", CancellationToken);

			switch (stream)
			{
				case "!bookTicker":
					await Send($$"""{"s":"PAIR1","b":"10{{other}}","st":{{other}} }""");
					await Send($$"""{"s":"PAIR1","b":"10{{market}}","st":{{market}} }""");
					break;
				case "!ticker@arr":
					await Send($$"""[{"s":"PAIR1","c":"10{{other}}","st":{{other}} },{"s":"PAIR1","c":"10{{market}}","st":{{market}} }]""");
					break;
				case "!forceOrder@arr":
					foreach (var st in new[] { other, market })
					{
						await Send($$"""
							{"e":"forceOrder","E":1591154240950,"o":{"s":"PAIR1","S":"SELL","o":"LIMIT","f":"IOC","p":"10{{st}}","X":"FILLED","st":{{st}} } }
							""");
					}
					break;
				default:
					throw new InvalidOperationException(stream);
			}

			var message = await reader.WaitAsync<Message>(IsData, _timeout, CancellationToken);
			if (stream == "!forceOrder@arr")
			{
				var order = (ExecutionMessage)message;
				AreEqual(board, order.SecurityId.BoardCode);
				AreEqual(100m + market, order.OrderPrice);

				// The documented format also allows st beside o instead of inside it.
				foreach (var st in new[] { other, market })
					await Send($$"""{"e":"forceOrder","E":1591154240951,"o":{"s":"PAIR2","S":"BUY","o":"LIMIT","f":"IOC","p":"20{{st}}","X":"FILLED"},"st":{{st}} }""");

				order = (ExecutionMessage)await reader.WaitAsync<Message>(IsData, _timeout, CancellationToken);
				AreEqual(board, order.SecurityId.BoardCode);
				AreEqual(200m + market, order.OrderPrice);
			}
			else
			{
				var quote = (Level1ChangeMessage)message;
				AreEqual(board, quote.SecurityId.BoardCode);
				var field = stream == "!bookTicker" ? Level1Fields.BestBidPrice : Level1Fields.LastTradePrice;
				AreEqual(100m + market, quote.TryGetDecimal(field));
			}
		}

		IsNull(await reader.TryWaitAsync<Message>(IsData, TimeSpan.FromMilliseconds(200), CancellationToken));
	}

	/// <summary>Binance sends working type and zero stop price even for regular futures orders.</summary>
	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task MovingFuturesLimitFromAccountEventDoesNotSubmitStopFields()
	{
		string reply = null;
		await using var rest = new HistoryHttpServer(() => reply, CancellationToken);
		using var socket = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			if (uri.Scheme == "wss")
				return new Uri(socket.Endpoint);

			reply = uri.AbsolutePath switch
			{
				"/fapi/v1/time" => ServerTime(),
				"/fapi/v1/listenKey" => """{"listenKey":"test"}""",
				_ => "{}",
			};
			return new Uri(rest.Address, uri.PathAndQuery);
		})
		{
			Key = "test-key".Secure(), Secret = "test-secret".Secure(), Sections = [BinanceSections.Futures],
		};
		await using var harness = new MarketDataTestHarness(adapter);
		var connect = harness.ConnectAsync(_timeout, CancellationToken);
		using var peer = await socket.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await connect;

		var reader = harness.CreateReader();
		await WebSocketTestServer.SendTextAsync(peer, """
			{"e":"ORDER_TRADE_UPDATE","T":1750515742297,"E":1750515742303,
			 "o":{"c":"x-an4PdtVk-11","i":42,"s":"SOLUSDT","S":"BUY","o":"LIMIT","ot":"LIMIT",
			 "f":"GTC","q":"0.2","x":"NEW","X":"NEW","ap":"0","p":"58.4","sp":"0","wt":"CONTRACT_PRICE","T":1750515742297}}
			""", CancellationToken);
		var active = await reader.WaitAsync<ExecutionMessage>(null, _timeout, CancellationToken);
		AreEqual(OrderTypes.Limit, active.OrderType);
		AreEqual(OrderStates.Active, active.OrderState);

		await adapter.SendInMessageAsync(new OrderRegisterMessage
		{
			TransactionId = 12, SecurityId = active.SecurityId, Side = active.Side.Value,
			Volume = active.Balance.Value, Price = 58.5m, OrderType = active.OrderType, Condition = active.Condition,
		}, CancellationToken);

		AreEqual("/fapi/v1/order", rest.RequestTarget.Split('?')[0]);
		var data = rest.RequestBody + rest.RequestTarget;
		IsTrue(data.Contains("price=58.5", StringComparison.Ordinal));
		IsFalse(data.Contains("stopPrice=", StringComparison.Ordinal));
		IsFalse(data.Contains("workingType=", StringComparison.Ordinal));
		IsNull(active.Condition);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task TrailingUpdateKeepsTheActivationRateAndCurrentStopSeparate()
	{
		var reply = "";
		await using var rest = new HistoryHttpServer(() => reply, CancellationToken);
		using var socket = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			if (uri.Scheme == "wss")
				return new Uri(socket.Endpoint);

			reply = uri.AbsolutePath == "/fapi/v1/listenKey" ? """{"listenKey":"test"}""" : ServerTime();
			return new Uri(rest.Address, uri.PathAndQuery);
		})
		{
			Key = "test-key".Secure(), Secret = "test-secret".Secure(), Sections = [BinanceSections.Futures],
		};
		await using var harness = new MarketDataTestHarness(adapter);
		var connect = harness.ConnectAsync(_timeout, CancellationToken);
		using var peer = await socket.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await connect;

		var reader = harness.CreateReader();
		await WebSocketTestServer.SendTextAsync(peer, """
			{"e":"ALGO_UPDATE","T":1750515742297,"E":1750515742303,
			 "o":{"caid":"x-an4PdtVk-11","aid":42,"s":"SOLUSDT","S":"SELL","o":"TRAILING_STOP_MARKET",
			 "f":"GTC","q":"0.2","X":"NEW","R":true,"p":"0","wt":"CONTRACT_PRICE","tp":"60.1697","AP":"60.23","cr":"0.1"}}
			""", CancellationToken);

		var active = await reader.WaitAsync<ExecutionMessage>(m => m.OrderId == 42, _timeout, CancellationToken);
		var trail = (ITrailingStopOrderCondition)active.Condition;
		IsTrue(trail.IsTrailing);
		AreEqual(60.23m, trail.ActivationPrice);
		AreEqual(0.1m, trail.CallbackRate);
		AreEqual(60.1697m, trail.TrailingStopPrice);
	}

	/// <summary>Follows a COIN-M stop through registration, lookup, cancellation and the account event.</summary>
	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task CoinFuturesStopUsesAlgoServiceForItsEntireLifetime()
	{
		const string stop = """
			{"algoId":42,"clientAlgoId":"x-an4PdtVk-11","algoStatus":"NEW","orderType":"STOP_MARKET",
			 "symbol":"BTCUSD_PERP","side":"SELL","quantity":"2","triggerPrice":"65000","timeInForce":"GTC",
			 "price":"0","activatePrice":"","callbackRate":"","createTime":1750515742297}
			""";
		string reply = null;
		await using var rest = new HistoryHttpServer(() => reply, CancellationToken);
		using var socket = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri =>
		{
			if (uri.Scheme == "wss")
				return new Uri(socket.Endpoint);

			reply = uri.AbsolutePath switch
			{
				"/fapi/v1/time" or "/dapi/v1/time" => ServerTime(),
				"/dapi/v1/listenKey" => """{"listenKey":"test"}""",
				"/dapi/v1/openOrders" => "[]",
				"/dapi/v1/openAlgoOrders" => $"[{stop}]",
				"/dapi/v1/algoOrder" => stop,
				_ => "{}",
			};
			return new Uri(rest.Address, uri.PathAndQuery);
		})
		{
			Key = "test-key".Secure(), Secret = "test-secret".Secure(), Sections = [BinanceSections.FuturesCoin],
		};
		await using var harness = new MarketDataTestHarness(adapter);
		var connect = harness.ConnectAsync(_timeout, CancellationToken);
		using var peer = await socket.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await connect;

		var id = new SecurityId { BoardCode = BoardCodes.BinanceCoin, SecurityCode = "BTCUSD_PERP" };
		await adapter.SendInMessageAsync(new OrderRegisterMessage
		{
			TransactionId = 11, SecurityId = id, Side = Sides.Sell, Volume = 2,
			OrderType = OrderTypes.Conditional,
			Condition = new BinanceOrderCondition { Type = BinanceOrderConditionTypes.StopLoss, StopPrice = 65000 },
		}, CancellationToken);
		AreEqual("POST", rest.RequestMethod);
		AreEqual("/dapi/v1/algoOrder", rest.RequestTarget.Split('?')[0]);
		var data = rest.RequestBody + rest.RequestTarget;
		IsTrue(data.Contains("triggerPrice=65000", StringComparison.Ordinal));
		IsTrue(data.Contains("algoType=CONDITIONAL", StringComparison.Ordinal));
		IsTrue(data.Contains("clientAlgoId=x-an4PdtVk-11", StringComparison.Ordinal));

		var reader = harness.CreateReader();
		await adapter.SendInMessageAsync(new OrderStatusMessage { IsSubscribe = true, TransactionId = 12 }, CancellationToken);
		AreEqual("GET", rest.RequestMethod);
		AreEqual("/dapi/v1/openAlgoOrders", rest.RequestTarget.Split('?')[0]);
		var active = await reader.WaitAsync<ExecutionMessage>(null, _timeout, CancellationToken);
		AreEqual(id, active.SecurityId);
		AreEqual(OrderStates.Active, active.OrderState);
		AreEqual(11L, active.TransactionId);
		AreEqual(42L, active.OrderId);
		AreEqual(OrderTypes.Conditional, active.OrderType);
		AreEqual(65000m, ((BinanceOrderCondition)active.Condition).StopPrice);

		await adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 13, SecurityId = id, OriginalTransactionId = 11, OrderId = active.OrderId,
		}, CancellationToken);
		AreEqual("DELETE", rest.RequestMethod);
		AreEqual("/dapi/v1/algoOrder", rest.RequestTarget.Split('?')[0]);
		IsTrue((rest.RequestBody + rest.RequestTarget).Contains("algoId=42", StringComparison.Ordinal));

		await WebSocketTestServer.SendTextAsync(peer, """
			{"e":"ALGO_UPDATE","T":1750515742297,"E":1750515742303,
			 "o":{"caid":"x-an4PdtVk-11","aid":42,"s":"BTCUSD_PERP","S":"SELL","o":"STOP_MARKET",
			 "f":"GTC","q":"2","X":"CANCELED","ap":"0","aq":"0","tp":"65000","p":"0","wt":"CONTRACT_PRICE"}}
			""", CancellationToken);
		var canceled = await reader.WaitAsync<ExecutionMessage>(null, _timeout, CancellationToken);
		AreEqual(id, canceled.SecurityId);
		AreEqual(42L, canceled.OrderId);
		AreEqual(11L, canceled.OriginalTransactionId);
		AreEqual(OrderStates.Done, canceled.OrderState);

		await adapter.SendInMessageAsync(new OrderRegisterMessage
		{
			TransactionId = 14, SecurityId = id, Side = Sides.Buy, Volume = 2, Price = 65000, OrderType = OrderTypes.Limit,
		}, CancellationToken);
		AreEqual("POST", rest.RequestMethod);
		AreEqual("/dapi/v1/order", rest.RequestTarget.Split('?')[0]);
		await adapter.SendInMessageAsync(new OrderCancelMessage
		{
			TransactionId = 15, SecurityId = id, OriginalTransactionId = 14, OrderId = 42,
		}, CancellationToken);
		AreEqual("DELETE", rest.RequestMethod);
		AreEqual("/dapi/v1/order", rest.RequestTarget.Split('?')[0]);
		IsTrue((rest.RequestBody + rest.RequestTarget).Contains("orderId=42", StringComparison.Ordinal));
	}
}
