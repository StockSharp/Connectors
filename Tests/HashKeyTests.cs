namespace StockSharp.Connectors.Tests;

using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.HashKey;
using StockSharp.HashKey.Native;
using StockSharp.HashKey.Native.Model;

/// <summary>HashKey Global connection settings.</summary>
[TestClass]
public class HashKeyTests : BaseTestClass
{
	/// <summary>Route market data to Global and preserve signed account queries verbatim.</summary>
	[TestMethod]
	public void OnlyMarketRequestsSelectGlobalSite()
	{
		using var adapter = new HashKeyMessageAdapter(new IncrementalIdGenerator());
		using var client = new HashKeyRestClient(adapter.RestEndpoint, null, null);
		AreEqual("?site=BMA", client.CreateUri("api/v1/exchangeInfo", null).Query);
		AreEqual("?symbol=BTCUSDT&site=BMA", client.CreateUri("quote/v1/depth", "symbol=BTCUSDT").Query);
		AreEqual("?symbol=BTCUSDT&site=BMA", client.CreateUri("quote/v2/markPrice", "symbol=BTCUSDT").Query);
		AreEqual("?signature=abc", client.CreateUri("api/v1/account", "signature=abc").Query);
		AreEqual(string.Empty, client.CreateUri("api/v1/time", null).Query);
	}

	/// <summary>Saved demo URLs use the shared sandbox, never production.</summary>
	[TestMethod]
	public async Task UpgradeSandboxEndpoints()
	{
		using var adapter = new HashKeyMessageAdapter(new IncrementalIdGenerator());
		var storage = new SettingsStorage();
		storage.SetValue(nameof(adapter.IsDemo), true);
		storage.SetValue(nameof(adapter.RestEndpoint), "https://api-glb.sim.hashkeydev.com");
		storage.SetValue(nameof(adapter.PublicWebSocketEndpoint), "wss://stream-glb.sim.hashkeydev.com/quote/ws/v2");
		storage.SetValue(nameof(adapter.PrivateWebSocketEndpoint), "wss://stream-glb.sim.hashkeydev.com/api/v1/ws");
		await adapter.LoadAsync(storage, CancellationToken);

		IsTrue(adapter.IsDemo);
		AreEqual("https://api-pro.sim.hashkeydev.com", adapter.RestEndpoint);
		AreEqual("wss://stream-pro.sim.hashkeydev.com/quote/ws/v2", adapter.PublicWebSocketEndpoint);
		AreEqual("wss://stream-pro.sim.hashkeydev.com/api/v1/ws", adapter.PrivateWebSocketEndpoint);
	}

	/// <summary>Both subscription directions address Global at the message root.</summary>
	[TestMethod]
	public void SubscriptionsSelectGlobalSite()
	{
		foreach (var action in new[] { HashKeyWsEvents.Subscribe, HashKeyWsEvents.Cancel })
		{
			var request = JObject.FromObject(new HashKeyWsSubscriptionRequest
			{
				Topic = HashKeyWsTopics.BestBidOffer,
				Event = action,
				Params = new() { Symbol = "BTCUSDT" },
			});

			AreEqual("BMA", (string)request["site"]);
			AreEqual("BTCUSDT", (string)request["params"]["symbol"]);
		}
	}

	/// <summary>Fresh and saved Global profiles use the production endpoints.</summary>
	[TestMethod]
	public async Task DefaultAndSavedProfilesUseGlobalEndpoints()
	{
		using var adapter = new HashKeyMessageAdapter(new IncrementalIdGenerator());
		CheckEndpoints();

		var storage = new SettingsStorage();
		storage.SetValue(nameof(adapter.RestEndpoint), "https://api-glb.hashkey.com/");
		storage.SetValue(nameof(adapter.PublicWebSocketEndpoint), "wss://stream-glb.hashkey.com/quote/ws/v2");
		storage.SetValue(nameof(adapter.PrivateWebSocketEndpoint), "wss://stream-glb.hashkey.com/api/v1/ws");
		await adapter.LoadAsync(storage, CancellationToken);
		CheckEndpoints();

		void CheckEndpoints()
		{
			AreEqual("https://api-pro.hashkey.com", adapter.RestEndpoint);
			AreEqual("wss://stream-pro.hashkey.com/quote/ws/v2", adapter.PublicWebSocketEndpoint);
			AreEqual("wss://stream-pro.hashkey.com/api/v1/ws", adapter.PrivateWebSocketEndpoint);
		}
	}

	/// <summary>Custom gateways must not be rewritten during migration.</summary>
	[TestMethod]
	public async Task PreserveCustomEndpoints()
	{
		using var adapter = new HashKeyMessageAdapter(new IncrementalIdGenerator());
		const string rest = "https://api-glb.hashkey.com.proxy.test";
		const string stream = "wss://stream-glb.hashkey.com/custom";
		var storage = new SettingsStorage();
		storage.SetValue(nameof(adapter.RestEndpoint), rest);
		storage.SetValue(nameof(adapter.PublicWebSocketEndpoint), stream);
		await adapter.LoadAsync(storage, CancellationToken);

		AreEqual(rest, adapter.RestEndpoint);
		AreEqual(stream, adapter.PublicWebSocketEndpoint);
	}
}
