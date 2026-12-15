namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Numerics;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.FluidDex;
using StockSharp.FluidDex.Native;
using StockSharp.FluidDex.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Tests for the FluidDex connector.
/// </summary>
[TestClass]
public class FluidDexTests : LiveMarketDataTestBase
{
	private const int _recentBlocks = 5_000;

	private static readonly (string Address, string SecurityCode)[] _livePools =
	[
		("0xf063bd202e45d6b2843102cb4ece339026645d4a", "USDE-USDT-F100"),
		("0x1dd125c32e4b5086c63cc13b3ca02c4a2a61fa9b", "SUSDE-USDT-F200"),
		("0xb96cee75211700bc148b95b1c907d726791f4457", "REUSD-USDT-F200"),
		("0xb9b87a1b79891a8c9251f501b1b5d71bc7c8aa24", "SUSDAI-USDT-F200"),
	];

	private (string Address, string SecurityCode) _livePool = _livePools[0];
	private DateTime _swapTime;

	[TestInitialize]
	public async Task SelectPoolWithRecentSwapsAsync()
	{
		if (TestContext.TestName is not (nameof(Ticks) or nameof(Candles)))
			return;

		using var adapter = (FluidDexMessageAdapter)CreateAdapter();
		using var client = new FluidDexRpcClient(adapter.RpcEndpoint, adapter.Chain,
			adapter.FactoryAddress, adapter.ResolverAddress, null, null);

		var latest = await client.GetLatestBlockNumberAsync(CancellationToken);
		var from = BigInteger.Max(BigInteger.Zero, latest - _recentBlocks + 1);
		foreach (var pool in _livePools)
		{
			var logs = await client.GetLogsAsync(new FluidDexMarket { PoolId = pool.Address },
				from, latest, CancellationToken);
			var latestSwap = logs.Where(log => !log.IsRemoved).MaxBy(log => log.BlockNumber.ParseInteger());
			if (latestSwap is null)
				continue;

			var block = latestSwap.BlockNumber.ParseInteger();
			_livePool = pool;
			_swapTime = await client.GetBlockTimeAsync(block, CancellationToken);
			TestContext.WriteLine($"Selected {pool.SecurityCode} with a swap in block {block} at {_swapTime:O}.");
			return;
		}

		Fail($"No swaps in the last {_recentBlocks} Ethereum blocks for {string.Join(", ", _livePools.Select(pool => pool.SecurityCode))}.");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(6000, CooperativeCancellation = true)]
	public async Task SocketStartupIsBoundedWhenThePeerDoesNotRespond(bool acceptUpgrade)
	{
		using var server = new WebSocketTestServer();
		using var client = new FluidDexSocketClient(server.Endpoint, TimeSpan.FromMilliseconds(500));
		var starting = client.ConnectAsync([new FluidDexMarket { PoolId = _livePools[0].Address }], CancellationToken).AsTask();
		using var socket = acceptUpgrade ? await server.AcceptAsync(CancellationToken) : null;
		if (socket is not null)
		{
			var request = await WebSocketTestServer.ReadRequestAsync(socket, CancellationToken);
			AreEqual("eth_subscribe", request.Value<string>("method"));
		}

		var error = await ThrowsAsync<TimeoutException>(() => starting.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken));
		IsTrue(error.Message.StartsWith("Fluid DEX WebSocket startup", StringComparison.Ordinal), error.Message);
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
				Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":[]}"""),
			};
			if (attempts == 1)
				response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
			return response;
		}, CancellationToken);
		using var adapter = new FluidDexMessageAdapter(new IncrementalIdGenerator());
		using var client = new FluidDexRpcClient(server.Address.AbsoluteUri, FluidDexChains.Ethereum, adapter.FactoryAddress, adapter.ResolverAddress, null, null);

		await client.GetLogsAsync(new FluidDexMarket { PoolId = "0x667701e51b4d1ca244f17c78f7ab8744b4c99f9b" }, 90, 100, CancellationToken);

		var times = server.RequestTimes.ToArray();
		AreEqual(2, times.Length);
		IsTrue(times[1] - times[0] >= TimeSpan.FromSeconds(1), "The native retry loop must wait for the full server delay.");
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LogQueriesRetryTheSameRangeWhenAnRpcNodeLagsBehindItsHead(int failures)
	{
		var attempts = 0;
		using var client = CreateLogClient(payload =>
		{
			AreEqual("eth_getLogs", payload["method"].Value<string>());
			AreEqual("0x5a", payload["params"][0]["fromBlock"].Value<string>());
			AreEqual("0x64", payload["params"][0]["toBlock"].Value<string>());
			var response = new JObject { ["jsonrpc"] = "2.0", ["id"] = payload["id"] };
			if (attempts++ < failures)
				response["error"] = new JObject { ["code"] = -32602, ["message"] = "block range extends beyond current head block" };
			else
				response["result"] = new JArray();
			return response;
		});

		var logs = await client.GetLogsAsync(new FluidDexMarket { PoolId = "0x667701e51b4d1ca244f17c78f7ab8744b4c99f9b" }, 90, 100, CancellationToken);

		AreEqual(0, logs.Length);
		AreEqual(failures + 1, attempts);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LogQueriesCoverEveryBlockWhenTheNodeLimitsTheRange()
	{
		var attempts = 0;
		using var client = CreateLogClient(payload =>
		{
			var filter = payload["params"][0];
			var from = filter.Value<string>("fromBlock").ParseInteger();
			var to = filter.Value<string>("toBlock").ParseInteger();
			var response = new JObject { ["jsonrpc"] = "2.0", ["id"] = payload["id"] };

			attempts++;
			if (to - from + 1 > 3)
				response["error"] = new JObject
				{
					["code"] = -32602,
					["message"] = "invalid params",
					["data"] = "Block range too large: maximum 3 blocks without an access key.",
				};
			else
				response["result"] = new JArray(Enumerable.Range((int)from, (int)(to - from + 1))
					.Select(block => new JObject { ["blockNumber"] = $"0x{block:x}" }));

			return response;
		});

		var logs = await client.GetLogsAsync(new FluidDexMarket { PoolId = _livePools[0].Address }, 90, 100, CancellationToken);
		IsTrue(logs.Select(log => (int)log.BlockNumber.ParseInteger()).SequenceEqual(Enumerable.Range(90, 11)));
		IsTrue(attempts < 11, "Do not fall back to a separate request per block.");
	}

	[TestMethod]
	[DataRow("block range extends beyond current head block", 100, 4)]
	[DataRow("invalid address", 100, 1)]
	[DataRow("invalid params", 100, 1)]
	[DataRow("Block range too large", 90, 1)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LogRetryIsBoundedAndDoesNotHideInvalidParameters(string message, int toBlock, int expectedAttempts)
	{
		var attempts = 0;
		using var client = CreateLogClient(payload =>
		{
			attempts++;
			return new JObject
			{
				["jsonrpc"] = "2.0", ["id"] = payload["id"],
				["error"] = new JObject { ["code"] = -32602, ["message"] = message },
			};
		});

		await ThrowsAsync<InvalidOperationException>(async () =>
			await client.GetLogsAsync(new FluidDexMarket { PoolId = _livePools[0].Address }, 90, toBlock, CancellationToken));

		AreEqual(expectedAttempts, attempts);
	}

	private FluidDexRpcClient CreateLogClient(Func<JObject, JObject> response)
	{
		using var adapter = new FluidDexMessageAdapter(new IncrementalIdGenerator());
		var client = new FluidDexRpcClient("https://rpc.example.test", FluidDexChains.Ethereum, adapter.FactoryAddress, adapter.ResolverAddress, null, null);
		HistoryHttpHandler.ReplaceClient(client, new HttpClient(new HistoryHttpHandler(request =>
		{
			var payload = JObject.Parse(request.Content.ReadAsStringAsync(CancellationToken).GetAwaiter().GetResult());
			return new(HttpStatusCode.OK) { Content = new StringContent(response(payload).ToString()) };
		})), "_http");
		return client;
	}

	[TestMethod]
	[DataRow(990, 0, 990)]
	[DataRow(990, 1, 991)]
	[DataRow(999, 0, 999)]
	[DataRow(1000, 0, 1000)]
	[DataRow(1001, 0, 1000)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RecentBlockSearchStaysWithinRetainedHistory(int block, int seconds, int expected)
	{
		using var client = CreateClient(600);
		var result = await client.FindBlockAsync(DateTime.UnixEpoch.AddSeconds(block * 12 + seconds), 1000, CancellationToken);
		AreEqual(new BigInteger(expected), result);
	}

	[TestMethod]
	[DataRow(0, 0, 0)]
	[DataRow(0, 1, 1)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ArchiveSearchStillIncludesGenesis(int block, int seconds, int expected)
	{
		using var client = CreateClient(0);
		var result = await client.FindBlockAsync(DateTime.UnixEpoch.AddSeconds(block * 12 + seconds), 1000, CancellationToken);
		AreEqual(new BigInteger(expected), result);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task UnavailableOldHistoryStillFails()
	{
		using var client = CreateClient(600);
		var error = await ThrowsAsync<InvalidOperationException>(async () => await client.FindBlockAsync(DateTime.UnixEpoch.AddSeconds(500 * 12), 1000, CancellationToken));
		IsTrue(error.Message.Contains("pruned history"));
	}

	private FluidDexRpcClient CreateClient(int earliest)
	{
		using var adapter = new FluidDexMessageAdapter(new IncrementalIdGenerator());
		var client = new FluidDexRpcClient("https://rpc.example.test", FluidDexChains.Ethereum, adapter.FactoryAddress, adapter.ResolverAddress, null, null);
		HistoryHttpHandler.ReplaceClient(client, new HttpClient(new HistoryHttpHandler(request =>
		{
			var payload = JObject.Parse(request.Content.ReadAsStringAsync(CancellationToken).GetAwaiter().GetResult());
			var height = Convert.ToInt32(payload["params"][0].Value<string>()[2..], 16);
			var response = new JObject { ["jsonrpc"] = "2.0", ["id"] = payload["id"] };
			if (height < earliest)
				response["error"] = new JObject { ["code"] = 4444, ["message"] = "pruned history unavailable" };
			else
				response["result"] = new JObject { ["timestamp"] = "0x" + (height * 12).ToString("x") };
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToString()) };
		})), "_http");
		return client;
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new FluidDexMessageAdapter(new IncrementalIdGenerator())
	{
		RpcEndpoint = TestContext?.TestName is nameof(Ticks) or nameof(Candles)
			? "https://mainnet.gateway.tenderly.co"
			: null,
		Pools = _livePool.Address,
		DepthLevelCount = 3,
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = _livePool.SecurityCode,
		BoardCode = BoardCodes.FluidDex,
	};

	/// <inheritdoc />
	/// <remarks>
	/// Candles are rebuilt from swap logs: the start block is found by bisecting the chain and
	/// every matched log costs another block read.
	/// </remarks>
	protected override TimeSpan DataTimeout => TimeSpan.FromSeconds(60);

	/// <inheritdoc />
	protected override void ConfigureSubscription(MarketDataMessage message)
	{
		if (message.DataType2 == DataType.Ticks)
		{
			message.From = _swapTime.AddSeconds(-1);
			message.To = _swapTime.AddSeconds(1);
		}
		else if (message.DataType2.IsTFCandles)
		{
			var interval = message.GetTimeFrame();
			var open = new DateTime(_swapTime.Ticks / interval.Ticks * interval.Ticks, DateTimeKind.Utc);
			message.From = open;
			message.To = (open + interval).AddTicks(-1);
		}
		else
			return;

		message.Count = 1;
	}
}
