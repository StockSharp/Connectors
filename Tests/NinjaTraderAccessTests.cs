namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.NinjaTrader;
using StockSharp.NinjaTrader.Native;

/// <summary>Checks the NinjaTrader adapter against the Tradovate authentication and market data contracts.</summary>
[TestClass]
public class NinjaTraderAccessTests : BaseTestClass
{
	/// <summary>Verifies trading environment isolation and persistence of a custom market feed.</summary>
	[TestMethod]
	public async Task EnvironmentsShareMarketDataButKeepSeparateTradingEndpoints()
	{
		using var adapter = new NinjaTraderMessageAdapter(new IncrementalIdGenerator());
		AreEqual("wss://md.tradovateapi.com/v1/websocket", adapter.MarketWebSocketEndpoint);
		AreEqual(adapter.MarketWebSocketEndpoint, adapter.DemoMarketWebSocketEndpoint);
		AreEqual("https://demo.tradovateapi.com/v1/", adapter.DemoRestEndpoint);
		AreEqual("https://live.tradovateapi.com/v1/", adapter.RestEndpoint);
		AreEqual("wss://demo.tradovateapi.com/v1/websocket", adapter.DemoAccountWebSocketEndpoint);
		AreEqual("wss://live.tradovateapi.com/v1/websocket", adapter.AccountWebSocketEndpoint);

		adapter.IsDemo = true;
		adapter.DemoMarketWebSocketEndpoint = "wss://market.example.invalid/demo";
		using var restored = new NinjaTraderMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(adapter, restored, CancellationToken);
		IsTrue(restored.IsDemo);
		AreEqual(adapter.DemoMarketWebSocketEndpoint, restored.DemoMarketWebSocketEndpoint);
		AreEqual(adapter.MarketWebSocketEndpoint, restored.MarketWebSocketEndpoint);
	}

	/// <summary>Verifies token selection when the broker supplies a separate market data token or only a session token.</summary>
	/// <param name="marketToken">Optional market data token in the response.</param>
	/// <param name="expected">Token expected on the market data connection.</param>
	[TestMethod]
	[DataRow(null, "access")]
	[DataRow("market", "market")]
	[CLSCompliant(false)]
	public async Task MarketSessionAcceptsDocumentedTokenResponses(string marketToken, string expected)
	{
		await using var server = new HistoryHttpServer(() =>
			$$"""{"accessToken":"access","mdAccessToken":"{{marketToken}}","userId":1}""", CancellationToken);
		using var client = new NinjaTraderClient(server.Address.ToString(), "test", "password".Secure(),
			"app", "1.0", "device", "123", "test".Secure());
		await client.Authenticate(true, CancellationToken);
		AreEqual("/auth/accesstokenrequest", server.RequestTarget);
		AreEqual("access", client.AccessToken.UnSecure());
		AreEqual(expected, client.MarketDataAccessToken.UnSecure());
	}

	/// <summary>Checks that a failed login releases the previous client before another attempt.</summary>
	[TestMethod]
	public async Task RejectedLoginCanBeRetriedWithoutReusingAClient()
	{
		await using var server = new HistoryHttpServer(() => """{"errorText":"No API access"}""", CancellationToken);
		using var adapter = new NinjaTraderMessageAdapter(new IncrementalIdGenerator())
		{
			Login = "test", Password = "test".Secure(), Key = "123".Secure(), Secret = "test".Secure(),
			IsDemo = true, DemoRestEndpoint = server.Address.ToString(), RestEndpoint = server.Address.ToString(),
			DemoMarketWebSocketEndpoint = "ws://127.0.0.1:1", DemoAccountWebSocketEndpoint = "ws://127.0.0.1:1",
		};
		var replies = new List<Message>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			replies.Add(message);
			return default;
		};
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		AreEqual(2, server.RequestTimes.Count);
		AreEqual(2, replies.OfType<ConnectMessage>().Count(m => m.Error?.Message == "No API access"));
	}
}
