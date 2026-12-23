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
	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

	private static string ServerTime() => $$"""{"serverTime":{{(long)DateTime.UtcNow.ToUnix(false)}}}""";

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

		// The exchange accepts the depth socket but rejects the ticker handshake.
		client.SubscribeTicker(BinanceSections.Futures, "BTCUSDT");
		client.SubscribeOrderBook(BinanceSections.Futures, "BTCUSDT", 100);
		await Task.Delay(TimeSpan.FromSeconds(5.1), CancellationToken);
		var connecting = client.ProcessSubscriptions(CancellationToken).AsTask();
		using var peer = await server.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		var rejection = await ThrowsAsync<AggregateException>(() => connecting);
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
