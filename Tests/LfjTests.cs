namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Numerics;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Lfj;
using StockSharp.Lfj.Native;
using StockSharp.Lfj.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Tests for the Lfj connector.
/// </summary>
[TestClass]
[RegionalLiveTests(nameof(Ticks))]
[RegionalLiveTests(nameof(Candles))]
public class LfjTests : LiveMarketDataTestBase
{
	[CLSCompliant(false)]
	[TestMethod]
	[DataRow(2, 1)]
	[DataRow(4, 4)]
	[DataRow(0, 4)]
	[DataRow(4, 0)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task Level1ReportsOnlyAvailableLiquidity(int bidUnits, int askUnits)
	{
		const string pool = "0x1111111111111111111111111111111111111111";
		const string tokenX = LfjExtensions.WrappedAvaxAddress;
		const string tokenY = LfjExtensions.UsdcAddress;
		const int requested = 4;
		var quotes = 0;
		var replies = new Dictionary<string, string>
		{
			[LfjExtensions.AbiSelector("getFactory()")] = LfjExtensions.AbiAddress(LfjExtensions.FactoryV22Address),
			[LfjExtensions.AbiSelector("getTokenX()")] = LfjExtensions.AbiAddress(tokenX),
			[LfjExtensions.AbiSelector("getTokenY()")] = LfjExtensions.AbiAddress(tokenY),
			[LfjExtensions.AbiSelector("getBinStep()")] = LfjExtensions.AbiWord(10),
			[LfjExtensions.AbiSelector("getLBPairInformation(address,address,uint256)")] =
				LfjExtensions.AbiWord(10) + LfjExtensions.AbiAddress(pool) + LfjExtensions.AbiWord(1) + LfjExtensions.AbiWord(0),
			[LfjExtensions.AbiSelector("decimals()")] = LfjExtensions.AbiWord(0),
			[LfjExtensions.AbiSelector("symbol()")] = "544f4b".PadRight(64, '0'),
			[LfjExtensions.AbiSelector("name()")] = "544f4b".PadRight(64, '0'),
		};

		HistoryHttpServer rpc = null;
		await using var server = rpc = new HistoryHttpServer(() =>
		{
			var request = JObject.Parse(rpc.RequestBody);
			var result = request.Value<string>("method") switch
			{
				"eth_chainId" => "0xa86a",
				"eth_getCode" => "0x01",
				_ => "0x" + Call(request["params"][0].Value<string>("data")[2..10]),
			};
			return $$"""{"jsonrpc":"2.0","id":{{request["id"]}},"result":"{{result}}"}""";
		}, CancellationToken);

		string Call(string selector)
		{
			if (replies.TryGetValue(selector, out var value))
				return value;

			quotes++;
			if (selector == LfjExtensions.AbiSelector("getSwapOut(uint128,bool)"))
				return LfjExtensions.AbiWord(requested - bidUnits) + LfjExtensions.AbiWord(bidUnits * 5) + LfjExtensions.AbiWord(0);
			if (selector == LfjExtensions.AbiSelector("getSwapIn(uint128,bool)"))
				return LfjExtensions.AbiWord(askUnits * 6) + LfjExtensions.AbiWord(requested - askUnits) + LfjExtensions.AbiWord(0);
			return string.Empty;
		}

		var adapter = (LfjMessageAdapter)CreateAdapter();
		adapter.RpcEndpoint = server.Address.AbsoluteUri;
		adapter.Pools = $"{pool}|{tokenX}|{tokenY}|{TestSecurityId.SecurityCode}";
		adapter.ProbeVolume = requested;
		await using var harness = new MarketDataTestHarness(adapter);
		var timeout = TimeSpan.FromSeconds(4);
		await harness.ConnectAsync(timeout, CancellationToken);
		AreEqual(0, quotes, "Pool discovery must not depend on current liquidity.");

		var result = await harness.SubscribeAsync<Level1ChangeMessage>(DataType.Level1, TestSecurityId,
			null, null, timeout, CancellationToken);
		CheckData(result, "level1");
		var changes = result.Data.Changes;
		AreEqual((decimal)bidUnits, changes[Level1Fields.BestBidVolume]);
		AreEqual((decimal)askUnits, changes[Level1Fields.BestAskVolume]);
		AreEqual(bidUnits > 0 ? 5m : null, changes.TryGetValue(Level1Fields.BestBidPrice, out var bid) ? bid : null);
		AreEqual(askUnits > 0 ? 6m : null, changes.TryGetValue(Level1Fields.BestAskPrice, out var ask) ? ask : null);
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task OrderQuoteRequiresTheEntireAmount(bool sell)
	{
		var x = new LfjToken { Address = LfjExtensions.WrappedAvaxAddress };
		var y = new LfjToken { Address = LfjExtensions.UsdcAddress };
		var market = new LfjMarket
		{
			PoolId = "0x1111111111111111111111111111111111111111",
			PoolVersion = LfjPoolVersions.V22,
			BaseToken = x, TokenX = x, QuoteToken = y, TokenY = y,
		};
		var partial = "0x" + LfjExtensions.AbiWord(1) + LfjExtensions.AbiWord(1) + LfjExtensions.AbiWord(0);
		await using var server = new HistoryHttpServer(() =>
			$$"""{"jsonrpc":"2.0","id":1,"result":"{{partial}}"}""", CancellationToken);
		using var client = new LfjRpcClient(server.Address.AbsoluteUri, null, null);
		await ThrowsAsync<InvalidOperationException>(async () => await client.GetQuoteAsync(market,
			sell ? LfjTradeTypes.ExactInput : LfjTradeTypes.ExactOutput, 2, CancellationToken));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(6000, CooperativeCancellation = true)]
	public async Task SocketStartupIsBoundedWhenThePeerDoesNotRespond(bool acceptUpgrade)
	{
		using var server = new WebSocketTestServer();
		using var client = new LfjSocketClient(server.Endpoint, TimeSpan.FromMilliseconds(500));
		var starting = client.ConnectAsync([new LfjMarket
		{
			PoolId = "0x1111111111111111111111111111111111111111",
			PoolVersion = LfjPoolVersions.V22,
		}], CancellationToken).AsTask();
		using var socket = acceptUpgrade ? await server.AcceptAsync(CancellationToken) : null;
		if (socket is not null)
		{
			var request = await WebSocketTestServer.ReadRequestAsync(socket, CancellationToken);
			AreEqual("eth_subscribe", request.Value<string>("method"));
		}

		var error = await ThrowsAsync<TimeoutException>(() => starting.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken));

		IsTrue(error.Message.Contains("LFJ WebSocket"), error.Message);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RpcReadHonorsRetryAfter()
	{
		var timer = Stopwatch.StartNew();
		var requests = new List<TimeSpan>();
		using var client = new LfjRpcClient("https://rpc.example.test", null, null);
		HistoryHttpHandler.ReplaceClient(client, new(new HistoryHttpHandler(_ =>
		{
			requests.Add(timer.Elapsed);
			if (requests.Count == 1)
			{
				var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
				{
					Content = new StringContent("rate limited"),
				};
				response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
				return response;
			}
			return new(HttpStatusCode.OK)
			{
				Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":"0x64"}"""),
			};
		})), "_http");

		var block = await client.GetLatestBlockNumberAsync(CancellationToken);

		AreEqual(new BigInteger(100), block);
		AreEqual(2, requests.Count);
		IsTrue(requests[1] - requests[0] >= TimeSpan.FromMilliseconds(950),
			$"RPC retried before Retry-After elapsed: {requests[1] - requests[0]}.");
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter()
	{
		// Quotes and historical swaps use HTTP RPC; no check needs a live log subscription.
		return new LfjMessageAdapter(new IncrementalIdGenerator())
		{
			WebSocketEndpoint = null,
		};
	}

	// Chain verification, pool loading and token metadata use several sequential public RPC reads.
	protected override TimeSpan ConnectTimeout => TimeSpan.FromSeconds(60);

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "WAVAX-USDC-LB10",
		BoardCode = BoardCodes.Lfj,
	};

	/// <inheritdoc />
	protected override void ConfigureSubscription(MarketDataMessage message)
	{
		if (message.DataType2 == DataType.Ticks || message.DataType2.IsTFCandles)
		{
			// This on-chain minute contains swaps; recent minutes can have no trades in this pool.
			message.From = new DateTime(2026, 10, 19, 22, 15, 0, DateTimeKind.Utc);
			message.To = message.From.Value.AddMinutes(1);
			message.Count = 1;
		}
	}
}
