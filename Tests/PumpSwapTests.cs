namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;
using StockSharp.PumpSwap;
using StockSharp.PumpSwap.Native;
using StockSharp.PumpSwap.Native.Model;

/// <summary>
/// Tests for the PumpSwap connector.
/// </summary>
[TestClass]
public class PumpSwapTests : LiveMarketDataTestBase
{
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RejectedSignaturesDoNotExhaustTransactionHistory()
	{
		const string pool = "2uF4Xh61rDwxnG9woyxsVQP7zuA6kLFpb3NvnRQeoiSd";
		var failed = Enumerable.Range(1, 100).Select(i => new JObject
		{
			["signature"] = $"failed-{i}",
			["err"] = new JObject { ["InstructionError"] = new JArray(0, "InvalidArgument") },
		});
		var recent = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
		var successful = Enumerable.Range(0, 4).Select(i => new JObject
		{
			["signature"] = $"success-{i}",
			["blockTime"] = (long)recent.AddSeconds(-i).ToUnix(),
		});
		HistoryHttpServer rpc = null;
		await using var server = rpc = new HistoryHttpServer(() =>
		{
			var request = JObject.Parse(rpc.RequestBody);
			var config = request["params"][1];
			var page = config.Value<string>("before") == "failed-100" ? successful : failed;
			var data = new JArray(page.Take(config.Value<int>("limit")));
			return $$"""{"jsonrpc":"2.0","id":{{request["id"]}},"result":{{data}}}""";
		}, CancellationToken);
		using var client = new PumpSwapRpcClient(server.Address.AbsoluteUri, PumpSwapClusters.Mainnet, null, null);

		var signatures = await client.GetHistorySignaturesAsync(pool, recent.AddMinutes(-1), recent.AddSeconds(-1), 2, CancellationToken)
			.ToArrayAsync(CancellationToken);

		CollectionAssert.AreEqual(new[] { "success-1", "success-2" }, signatures);
		AreEqual(2, server.RequestTimes.Count);

		var bounded = await client.GetHistorySignaturesAsync(pool, recent.AddSeconds(-1), recent, 3, CancellationToken)
			.ToArrayAsync(CancellationToken);
		CollectionAssert.AreEqual(new[] { "success-0", "success-1" }, bounded);
		AreEqual(4, server.RequestTimes.Count);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RpcHistoryWaitsForTheServersRetryAfter()
	{
		var attempts = 0;
		await using var server = new HistoryHttpServer(() =>
		{
			var response = new HttpResponseMessage(++attempts == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
			{
				Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":{"slot":123}}"""),
			};
			if (attempts == 1)
				response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
			return response;
		}, CancellationToken);
		using var client = new PumpSwapRpcClient(server.Address.AbsoluteUri, PumpSwapClusters.Mainnet, null, null);

		await client.GetTransactionAsync(new string('1', 64), CancellationToken);

		var times = server.RequestTimes.ToArray();
		AreEqual(2, times.Length);
		IsTrue(times[1] - times[0] >= TimeSpan.FromSeconds(1), "The native retry loop must wait for the full server delay.");
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ARepeatedHistoryConnectionFailureEscapesAfterTheRetryLimit()
	{
		var attempts = 0;
		var expected = new HttpRequestException("Connection reset by peer.");
		using var client = new PumpSwapRpcClient("https://rpc.example.test", PumpSwapClusters.Mainnet, null, null);
		HistoryHttpHandler.ReplaceClient(client, new HttpClient(new HistoryHttpHandler(_ =>
		{
			attempts++;
			throw expected;
		})) { BaseAddress = new("https://rpc.example.test") }, "_httpClient");

		var actual = await ThrowsAsync<HttpRequestException>(async () =>
			await client.GetTransactionAsync(new string('1', 64), CancellationToken));

		AreEqual(expected, actual);
		AreEqual(3, attempts);
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task TransactionHistoryRetriesAResetConnection(int failures)
	{
		var attempts = 0;
		using var client = new PumpSwapRpcClient("https://rpc.example.test", PumpSwapClusters.Mainnet, null, null);
		HistoryHttpHandler.ReplaceClient(client, new HttpClient(new HistoryHttpHandler(_ =>
		{
			if (attempts++ < failures)
				throw new HttpRequestException("Connection reset by peer.", new IOException("Connection reset by peer."));
			return new(HttpStatusCode.OK) { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":{"slot":123}}""") };
		})) { BaseAddress = new("https://rpc.example.test") }, "_httpClient");

		var transaction = await client.GetTransactionAsync(new string('1', 64), CancellationToken);

		AreEqual(123L, transaction.Slot);
		AreEqual(failures + 1, attempts);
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
		using var client = new PumpSwapRpcClient(http.BaseAddress.ToString(),
			PumpSwapClusters.Mainnet, null, null);
		HistoryHttpHandler.ReplaceClient(client, http, "_httpClient");

		var transaction = await client.GetTransactionAsync(new string('1', 64), CancellationToken);
		var request = JObject.Parse(await body);

		AreEqual("getTransaction", request["method"].Value<string>());
		AreEqual(1, request["params"][1]["maxSupportedTransactionVersion"].Value<int>());
		AreEqual(123L, transaction.Slot);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new PumpSwapMessageAdapter(new IncrementalIdGenerator())
	{
		// The default Solana endpoint throttles repeated getTransaction calls.
		RpcEndpoint = "https://solana-rpc.publicnode.com",
		// PUMP/USDC has frequent swaps within the bounded signature history.
		Pools = "2uF4Xh61rDwxnG9woyxsVQP7zuA6kLFpb3NvnRQeoiSd",

		// Each successful signature costs a separate getTransaction request.
		MaximumHistoryTransactions = 20,
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "PUMP-USDC",
		BoardCode = BoardCodes.PumpSwap,
	};

	/// <inheritdoc />
	protected override void ConfigureSubscription(MarketDataMessage message)
	{
		if (message.DataType2 == DataType.Ticks || message.DataType2.IsTFCandles)
		{
			message.From = (message.To ?? DateTime.UtcNow).AddDays(-1);
			message.Count = 1;
		}
	}
}
