namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.SynFutures;

/// <summary>SynFutures market discovery over a local Base RPC and market feed.</summary>
[TestClass]
public class SynFuturesTests : BaseTestClass
{
	/// <summary>A listed perpetual must reach the security lookup on the SynFutures board.</summary>
	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task ListedPerpetualAppearsInSecurityLookup()
	{
		await using var rpc = new HistoryHttpServer(() => """{"jsonrpc":"2.0","id":1,"result":"0x2105"}""", CancellationToken);
		await using var api = new HistoryHttpServer(() => """
			{"code":0,"data":[{
				"instrumentAddr":"0x1111111111111111111111111111111111111111",
				"expiry":4294967295,"symbol":"BTC/USDC",
				"baseToken":{"symbol":"BTC"},"quoteToken":{"symbol":"USDC"}
			}]}
			""", CancellationToken);
		using var socket = new WebSocketTestServer();
		var adapter = new SynFuturesMessageAdapter(new IncrementalIdGenerator())
		{
			ApiEndpoint = api.Address.AbsoluteUri,
			RpcEndpoint = rpc.Address.AbsoluteUri,
			WebSocketEndpoint = socket.Endpoint,
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		var timeout = TimeSpan.FromSeconds(5);
		var accept = socket.AcceptAsync(CancellationToken);
		await harness.ConnectAsync(timeout, CancellationToken);
		using var peer = await accept;
		var result = await harness.LookupSecuritiesAsync(new(), 10, timeout, CancellationToken);

		AreEqual("/v4/public/market/marketList?chainId=8453", api.RequestTarget);
		IsTrue(result.IsComplete);
		AreEqual(1, result.Securities.Length);
		AreEqual("BTC/USDC", result.Securities[0].SecurityId.SecurityCode);
		AreEqual(BoardCodes.SynFutures, result.Securities[0].SecurityId.BoardCode);
	}
}
