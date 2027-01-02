namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net.WebSockets;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.Mexc;

/// <summary>Incremental JSON depth for MEXC perpetual futures.</summary>
[TestClass]
public class MexcFuturesDepthTests : HistoryTestBase
{
	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);
	private static readonly SecurityId _btc = new() { BoardCode = BoardCodes.MexcFutures, SecurityCode = "BTC_USDT" };

	private static MexcMessageAdapter CreateFuturesAdapter(Func<Uri, Uri> resolveEndpoint)
	{
		var adapter = new MexcMessageAdapter(new IncrementalIdGenerator(), resolveEndpoint) { Sections = [MexcSections.Futures] };
		adapter.RemoveTransactionalSupport();
		adapter.ReConnectionSettings.ReAttemptCount = 2;
		return adapter;
	}

	private async Task<MessageReader> SubscribeAsync(MarketDataTestHarness harness)
	{
		await harness.ConnectAsync(_timeout, CancellationToken);
		var reader = harness.CreateReader();
		var id = harness.Adapter.TransactionIdGenerator.GetNextId();
		await harness.Adapter.SendInMessageAsync(new MarketDataMessage
		{
			IsSubscribe = true,
			TransactionId = id,
			DataType2 = DataType.MarketDepth,
			SecurityId = _btc,
			MaxDepth = 20,
		}, CancellationToken);
		var reply = await reader.WaitAsync<SubscriptionResponseMessage>(m => m.OriginalTransactionId == id, _timeout, CancellationToken);
		IsNull(reply.Error);
		return reader;
	}

	private static MarketDataTestHarness CreateHarness(HistoryHttpServer rest, WebSocketTestServer socket)
		=> new(CreateFuturesAdapter(uri => uri.Scheme == "https" ? rest.Address : new Uri(socket.Endpoint)));

	private void CheckErrors(MarketDataTestHarness harness)
	{
		var errors = harness.Errors;
		AreEqual(0, errors.Length, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
	}

	private static string Snapshot(long version)
		=> $$$"""{"success":true,"code":0,"data":{"version":{{{version}}},"timestamp":1798897164000,"cts":1798897163999,"bids":[[47078.8,186774,1]],"asks":[[47078.9,555393,1]]}}""";

	private Task SendBatchAsync(WebSocket socket, long begin, long end)
		=> WebSocketTestServer.SendTextAsync(socket, $$$"""
			{"symbol":"BTC_USDT","channel":"push.depth","ts":1798897165331,"data":{"cts":1798897165328,
			"begin":{{{begin}}},"end":{{{end}}},"version":{{{end}}},"bids":[[47078.8,0,0]],"asks":[[47078.9,59447,2]]}}
			""", CancellationToken);

	private async Task CheckSubscriptionAsync(WebSocket socket)
	{
		var request = await WebSocketTestServer.ReadRequestAsync(socket, CancellationToken).WaitAsync(_timeout, CancellationToken);
		AreEqual("sub.depth", (string)request["method"]);
		AreEqual("BTC_USDT", (string)request["param"]["symbol"]);
		IsTrue((bool)request["param"]["compress"]);
		await WebSocketTestServer.SendTextAsync(socket, """{"channel":"rs.sub.depth","data":"success","ts":1798897164861}""", CancellationToken);
	}

	private async Task<QuoteChangeMessage> ReadAsync(MessageReader reader, QuoteChangeStates state, long version)
	{
		var result = await reader.WaitAsync<Message>(m => m is QuoteChangeMessage or ErrorMessage, _timeout, CancellationToken);
		if (result is ErrorMessage error)
			Fail(error.Error.ToString());

		var message = (QuoteChangeMessage)result;
		AreEqual(_btc, message.SecurityId);
		AreEqual(state, message.State);
		AreEqual(version, message.SeqNum);
		return message;
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task SnapshotInsideBatchDuplicatesOverlapAndGap()
	{
		const long start = 45611138273;
		var version = start + 10;
		await using var rest = new HistoryHttpServer(() => Snapshot(version), CancellationToken);
		using var server = new WebSocketTestServer();
		await using var harness = CreateHarness(rest, server);
		var connection = server.AcceptAsync(CancellationToken);
		var reader = await SubscribeAsync(harness);
		using var socket = await connection;
		await CheckSubscriptionAsync(socket);
		await SendBatchAsync(socket, start, start + 500);
		await SendBatchAsync(socket, start + 501, start + 503);
		var snapshot = await ReadAsync(reader, QuoteChangeStates.SnapshotComplete, version);
		AreEqual("/api/v1/contract/depth/BTC_USDT?limit=20", rest.RequestTarget);
		AreEqual(1798897164000L.FromUnix(false), snapshot.ServerTime);
		AreEqual(47078.8m, snapshot.Bids.Single().Price);
		AreEqual(186774m, snapshot.Bids.Single().Volume);
		AreEqual(555393m, snapshot.Asks.Single().Volume);
		using var builder = new OrderBookIncrementBuilder(_btc);
		IsNotNull(builder.TryApply(snapshot));
		var first = await ReadAsync(reader, QuoteChangeStates.Increment, start + 500);
		AreEqual(1798897165331L.FromUnix(false), first.ServerTime);
		AreEqual(0m, first.Bids.Single().Volume);
		AreEqual(59447m, first.Asks.Single().Volume);
		var combined = builder.TryApply(first);
		AreEqual(0, combined.Bids.Length);
		AreEqual(59447m, combined.Asks.Single().Volume);
		await ReadAsync(reader, QuoteChangeStates.Increment, start + 503);

		await SendBatchAsync(socket, start + 501, start + 503);
		await SendBatchAsync(socket, start + 499, start + 510);
		await ReadAsync(reader, QuoteChangeStates.Increment, start + 510);
		AreEqual(1, rest.RequestTimes.Count);

		version = start + 530;
		await SendBatchAsync(socket, start + 520, start + 525);
		await ReadAsync(reader, QuoteChangeStates.SnapshotComplete, version);
		await SendBatchAsync(socket, start + 531, start + 536);
		await ReadAsync(reader, QuoteChangeStates.Increment, start + 536);
		AreEqual(2, rest.RequestTimes.Count);
		CheckErrors(harness);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task LaggingSnapshotPreservesQueuedBatches()
	{
		var requests = 0;
		await using var rest = new HistoryHttpServer(() => Snapshot(++requests == 1 ? 97 : 101), CancellationToken);
		using var server = new WebSocketTestServer();
		await using var harness = CreateHarness(rest, server);
		var connection = server.AcceptAsync(CancellationToken);
		var reader = await SubscribeAsync(harness);
		using var socket = await connection;
		await CheckSubscriptionAsync(socket);
		await SendBatchAsync(socket, 100, 103);
		await SendBatchAsync(socket, 104, 109);
		await ReadAsync(reader, QuoteChangeStates.SnapshotComplete, 101);
		await ReadAsync(reader, QuoteChangeStates.Increment, 103);
		await ReadAsync(reader, QuoteChangeStates.Increment, 109);
		AreEqual(2, rest.RequestTimes.Count);
		CheckErrors(harness);
	}

	[TestMethod]
	[Timeout(45000, CooperativeCancellation = true)]
	public async Task ReconnectResubscribesAndStartsWithFreshSnapshot()
	{
		var version = 100L;
		await using var rest = new HistoryHttpServer(() => Snapshot(version), CancellationToken);
		using var server = new WebSocketTestServer();
		await using var harness = CreateHarness(rest, server);
		var connection = server.AcceptAsync(CancellationToken);
		var reader = await SubscribeAsync(harness);
		using var first = await connection;
		await CheckSubscriptionAsync(first);
		await SendBatchAsync(first, 99, 102);
		await ReadAsync(reader, QuoteChangeStates.SnapshotComplete, version);
		await ReadAsync(reader, QuoteChangeStates.Increment, 102);

		version = 104;
		await first.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "Restart", CancellationToken);
		using var second = await server.AcceptAsync(CancellationToken).WaitAsync(_timeout, CancellationToken);
		await reader.WaitAsync<ConnectionLostMessage>(null, _timeout, CancellationToken);
		await reader.WaitAsync<ConnectionRestoredMessage>(null, _timeout, CancellationToken);
		await CheckSubscriptionAsync(second);
		await SendBatchAsync(second, 103, 105);
		await ReadAsync(reader, QuoteChangeStates.SnapshotComplete, version);
		await ReadAsync(reader, QuoteChangeStates.Increment, 105);
		AreEqual(2, rest.RequestTimes.Count);
		CheckErrors(harness);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(90000, CooperativeCancellation = true)]
	public async Task LiveBtcUsdtRecoversAfterSocketLoss()
	{
		SkipUnlessLive();
		using var server = new WebSocketTestServer();
		Uri upstream = null;
		var adapter = CreateFuturesAdapter(uri =>
		{
			if (uri.Scheme != "wss")
				return uri;

			upstream = uri;
			return new Uri(server.Endpoint);
		});

		await using var harness = new MarketDataTestHarness(adapter);
		var connection = server.AcceptAsync(CancellationToken);
		var reader = await SubscribeAsync(harness);

		// Relay the actual subscription and depth frames so only the disconnect is simulated.
		for (var session = 0; session < 2; session++)
		{
			using var local = await connection.WaitAsync(_timeout, CancellationToken);
			using var venue = new ClientWebSocket();
			await venue.ConnectAsync(upstream, CancellationToken);
			var request = await WebSocketTestServer.ReadTextAsync(local, CancellationToken).WaitAsync(_timeout, CancellationToken);
			await WebSocketTestServer.SendTextAsync(venue, request, CancellationToken);
			var reply = await WebSocketTestServer.ReadTextAsync(venue, CancellationToken);
			var ack = JObject.Parse(reply);
			AreEqual("rs.sub.depth", (string)ack["channel"]);
			AreEqual("success", (string)ack["data"]);
			await WebSocketTestServer.SendTextAsync(local, reply, CancellationToken);

			var check = CheckLiveBookAsync(reader);
			while (!check.IsCompleted)
			{
				var frame = await WebSocketTestServer.ReadTextAsync(venue, CancellationToken).WaitAsync(_timeout, CancellationToken);
				await WebSocketTestServer.SendTextAsync(local, frame, CancellationToken);
			}

			await check;

			if (session == 0)
			{
				connection = server.AcceptAsync(CancellationToken);
				await local.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "Restart", CancellationToken);
				await reader.WaitAsync<ConnectionLostMessage>(null, _timeout, CancellationToken);
				await reader.WaitAsync<ConnectionRestoredMessage>(null, _timeout, CancellationToken);
			}
			else
				await harness.DisconnectAsync(_timeout, CancellationToken);
		}

		CheckErrors(harness);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(60000, CooperativeCancellation = true)]
	public async Task LiveBtcUsdtSnapshotAndBatches()
	{
		SkipUnlessLive();
		await using var harness = new MarketDataTestHarness(CreateFuturesAdapter(null));
		var reader = await SubscribeAsync(harness);
		await CheckLiveBookAsync(reader);
		CheckErrors(harness);
	}

	private async Task CheckLiveBookAsync(MessageReader reader)
	{
		var snapshot = await reader.WaitAsync<QuoteChangeMessage>(null, _timeout, CancellationToken);
		AreEqual(_btc, snapshot.SecurityId);
		AreEqual(QuoteChangeStates.SnapshotComplete, snapshot.State);
		IsTrue(snapshot.SeqNum > 0);
		IsTrue(snapshot.ServerTime > DateTime.UnixEpoch);
		IsTrue(snapshot.Bids.Length > 0 && snapshot.Asks.Length > 0);
		IsTrue(snapshot.Bids[0].Price < snapshot.Asks[0].Price);
		IsTrue(snapshot.Bids.Concat(snapshot.Asks).All(q => q.Price > 0 && q.Volume > 0));

		using var builder = new OrderBookIncrementBuilder(_btc);
		IsNotNull(builder.TryApply(snapshot));
		var last = snapshot.SeqNum;
		for (var i = 0; i < 3; i++)
		{
			var update = await reader.WaitAsync<QuoteChangeMessage>(null, _timeout, CancellationToken);
			AreEqual(_btc, update.SecurityId);
			AreEqual(QuoteChangeStates.Increment, update.State);
			IsTrue(update.SeqNum > last);
			IsTrue(update.ServerTime > DateTime.UnixEpoch);
			IsTrue(update.Bids.Concat(update.Asks).All(q => q.Price > 0 && q.Volume >= 0));
			var combined = builder.TryApply(update);
			IsNotNull(combined);
			IsTrue(combined.Bids.Length > 0 && combined.Asks.Length > 0);
			IsTrue(combined.Bids[0].Price < combined.Asks[0].Price);
			last = update.SeqNum;
		}
	}
}
