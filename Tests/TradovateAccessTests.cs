namespace StockSharp.Connectors.Tests;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Tradovate;

/// <summary>Checks authentication retries on isolated Tradovate endpoints.</summary>
[TestClass]
public class TradovateAccessTests : BaseTestClass
{
	/// <summary>Ensures both sign-in attempts reach the demo server and report the broker error.</summary>
	[TestMethod]
	public async Task RejectedCredentialsDoNotBlockTheNextAttemptOrChangeEnvironments()
	{
		await using var live = new HistoryHttpServer(() => """{"errorText":"Wrong environment"}""", CancellationToken);
		await using var demo = new HistoryHttpServer(() => """{"errorText":"No API access"}""", CancellationToken);
		using var adapter = new TradovateMessageAdapter(new IncrementalIdGenerator())
		{
			Login = "test", Password = "test".Secure(), Key = "123".Secure(), Secret = "test".Secure(),
			IsDemo = true, DemoRestEndpoint = demo.Address.ToString(), RestEndpoint = live.Address.ToString(),
			MarketWebSocketEndpoint = "ws://127.0.0.1:1", DemoAccountWebSocketEndpoint = "ws://127.0.0.1:1",
		};
		var replies = new List<Message>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			replies.Add(message);
			return default;
		};
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		AreEqual(2, demo.RequestTimes.Count);
		AreEqual(0, live.RequestTimes.Count);
		AreEqual(2, replies.OfType<ConnectMessage>().Count(m => m.Error?.Message == "No API access"));
	}
}
