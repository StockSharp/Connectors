namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Messages;

/// <summary>Binance futures subscriptions and orders against local REST and WebSocket servers.</summary>
[TestClass]
public class BinanceFuturesTests : BaseTestClass
{
	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

	private static string ServerTime() => $$"""{"serverTime":{{(long)DateTime.UtcNow.ToUnix(false)}}}""";

	/// <summary>Checks both merged Level1 streams after the switch from individual symbol subscriptions.</summary>
	/// <param name="section">Requested futures market.</param>
	/// <param name="board">Expected StockSharp board.</param>
	/// <param name="market">Binance symbol type for the requested market.</param>
	[TestMethod]
	[DataRow(BinanceSections.Futures, BoardCodes.BinanceFut, 1)]
	[DataRow(BinanceSections.FuturesCoin, BoardCodes.BinanceCoin, 2)]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task MergedTickersStayOnTheirSubscribedBoard(BinanceSections section, string board, int market)
	{
		await using var rest = new HistoryHttpServer(ServerTime, CancellationToken);
		using var books = new WebSocketTestServer();
		using var tickers = new WebSocketTestServer();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), uri => uri.Scheme == "https"
			? new Uri(rest.Address, uri.PathAndQuery)
			: new Uri(uri.Query == "?streams=!bookTicker" ? books.Endpoint : tickers.Endpoint))
		{
			Sections = [section],
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(_timeout, CancellationToken);

		for (var i = 1; i <= 21; i++)
		{
			await adapter.SendInMessageAsync(new MarketDataMessage
			{
				IsSubscribe = true, TransactionId = i, DataType2 = DataType.Level1,
				SecurityId = new() { BoardCode = board, SecurityCode = $"PAIR{i}" },
			}, CancellationToken);
		}

		using var book = await books.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		using var ticker = await tickers.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		var reader = harness.CreateReader();

		// The same symbol on both streams makes the payload's st the only discriminator.
		await WebSocketTestServer.SendTextAsync(book, $$"""
			{"stream":"!bookTicker","data":{"s":"PAIR1","b":"999","st":{{3 - market}} } }
			""", CancellationToken);
		await WebSocketTestServer.SendTextAsync(book, $$"""
			{"stream":"!bookTicker","data":{"s":"PAIR1","b":"101","st":{{market}} } }
			""", CancellationToken);
		var quote = await reader.WaitAsync<Level1ChangeMessage>(null, _timeout, CancellationToken);
		AreEqual(board, quote.SecurityId.BoardCode);
		AreEqual(101m, (decimal)quote.Changes[Level1Fields.BestBidPrice]);

		await WebSocketTestServer.SendTextAsync(ticker, $$"""
			{"stream":"!ticker@arr","data":[{"s":"PAIR2","c":"999","st":{{3 - market}} },{"s":"PAIR2","c":"102","st":{{market}} }]}
			""", CancellationToken);
		quote = await reader.WaitAsync<Level1ChangeMessage>(null, _timeout, CancellationToken);
		AreEqual(board, quote.SecurityId.BoardCode);
		AreEqual(102m, (decimal)quote.Changes[Level1Fields.LastTradePrice]);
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
