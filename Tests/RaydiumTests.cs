namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Logging;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.Raydium;
using StockSharp.Raydium.Native;
using StockSharp.Raydium.Native.Model;

/// <summary>
/// Tests for the Raydium connector.
/// </summary>
[TestClass]
public class RaydiumTests : LiveMarketDataTestBase
{
	/// <summary>Polling survives a closed log stream, while invalid data remains an error.</summary>
	/// <param name="malformed">Whether to send invalid JSON instead of closing the stream.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task TickPollingSurvivesStreamClosure(bool malformed)
	{
		const string pool = "58oQChx4yWmvKdwLLZzBi4ChoCc2fqCUWBkwMihLYQo2";
		using var server = new WebSocketTestServer();
		using var adapter = new RaydiumMessageAdapter(new IncrementalIdGenerator())
		{
			StreamingEndpoint = server.Endpoint,
		};
		var requests = new List<Task<string>>();
		using var http = new HttpClient(new HistoryHttpHandler(request =>
		{
			requests.Add(request.Content.ReadAsStringAsync(CancellationToken));
			return new(HttpStatusCode.OK)
			{
				Content = new StringContent($$"""{"jsonrpc":"2.0","id":{{requests.Count}},"result":[]}"""),
			};
		}))
		{
			BaseAddress = new("https://rpc.example.test/"),
		};
		var rpc = new RaydiumRpcClient(http.BaseAddress.AbsoluteUri, RaydiumClusters.Mainnet, null, null);
		HistoryHttpHandler.ReplaceClient(rpc, http, "_httpClient");
		const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
		var type = typeof(RaydiumMessageAdapter);
		type.GetField("_rpcClient", fields).SetValue(adapter, rpc);
		var market = new RaydiumMarket { SecurityCode = TestSecurityId.SecurityCode, Pools = [new() { PoolAddress = pool }] };
		((Dictionary<string, RaydiumMarket>)type.GetField("_markets", fields).GetValue(adapter)).Add(market.SecurityCode, market);
		((Dictionary<string, RaydiumMarket>)type.GetField("_marketsByPool", fields).GetValue(adapter)).Add(pool, market);

		var report = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
		var errors = new List<Exception>();
		adapter.Log += log =>
		{
			if (log.Level == LogLevels.Warning && log.Message.Contains("WebSocket", StringComparison.Ordinal))
				report.TrySetResult(null);
		};
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is ErrorMessage error)
			{
				errors.Add(error.Error);
				report.TrySetResult(error.Error);
			}
			return default;
		};
		var connecting = adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		using var socket = await server.AcceptAsync(CancellationToken);
		var subscribe = await WebSocketTestServer.ReadRequestAsync(socket, CancellationToken);
		AreEqual("logsSubscribe", subscribe.Value<string>("method"));
		await WebSocketTestServer.ReplyAsync(socket, subscribe.Value<long>("id"), 42, CancellationToken);
		await connecting;
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 1, SecurityId = TestSecurityId, DataType2 = DataType.Ticks, IsSubscribe = true,
		}, CancellationToken);
		AreEqual(1, requests.Count);

		if (malformed)
		{
			await WebSocketTestServer.SendTextAsync(socket, "{invalid", CancellationToken);
			IsTrue(await report.Task.WaitAsync(CancellationToken) is JsonException);
			return;
		}

		await socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "Restart", CancellationToken);
		IsNull(await report.Task.WaitAsync(CancellationToken));
		await adapter.SendInMessageAsync(new TimeMessage(), CancellationToken);
		AreEqual(0, errors.Count);
		AreEqual(2, requests.Count);
		var poll = JObject.Parse(await requests[1]);
		AreEqual("getSignaturesForAddress", poll.Value<string>("method"));
		AreEqual(pool, poll["params"][0].Value<string>());
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task TransactionRequestAcceptsVersionOne()
	{
		Task<string> body = null;
		using var http = new HttpClient(new HistoryHttpHandler(request =>
		{
			body = request.Content.ReadAsStringAsync(CancellationToken);
			return new(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"jsonrpc":"2.0","id":1,"result":{"slot":123,"version":1,"blockTime":1760000000,"meta":{"err":null},"transaction":{"message":{"transactionConfig":{}}}}}"""),
			};
		}))
		{
			BaseAddress = new("https://rpc.example.test"),
		};
		using var client = new RaydiumRpcClient(http.BaseAddress.ToString(),
			RaydiumClusters.Mainnet, null, null);
		HistoryHttpHandler.ReplaceClient(client, http, "_httpClient");

		var transaction = await client.GetTransactionAsync(new string('1', 64), CancellationToken);
		var request = JObject.Parse(await body);

		AreEqual("getTransaction", request["method"].Value<string>());
		AreEqual(1, request["params"][1]["maxSupportedTransactionVersion"].Value<int>());
		AreEqual(123L, transaction.Slot);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new RaydiumMessageAdapter(new IncrementalIdGenerator())
	{
		// api.mainnet-beta.solana.com answers 429 to all but the first few getTransaction
		// calls, and the trade history reads one transaction per pool signature
		RpcEndpoint = "https://solana-rpc.publicnode.com",

		// pin both WSOL/USDC pools instead of taking whatever tops the volume ranking today
		Pools = "58oQChx4yWmvKdwLLZzBi4ChoCc2fqCUWBkwMihLYQo2|WSOL|USDC;" +
			"3ucNos4NbumPLZNWztqGHNFFgkHeRMBQAVemeeomsUxv|WSOL|USDC",
		MaximumDiscoveredPools = 0,
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "WSOL-USDC",
		BoardCode = BoardCodes.Raydium,
	};

	/// <inheritdoc />
	/// <remarks>
	/// Trades are rebuilt from the pool transaction log, which costs one JSON-RPC round trip
	/// per inspected signature, so a history request takes well over half a minute.
	/// </remarks>
	protected override TimeSpan DataTimeout => TimeSpan.FromSeconds(90);
}
