namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.Messages;
using StockSharp.Okex;

/// <summary>
/// Okex publishes market data without credentials.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class OkexMarketDataTests : LiveMarketDataTestBase
{
	[TestMethod]
	[DataRow(false, "ws.okx.com")]
	[DataRow(true, "wspap.okx.com")]
	public void WebSocketDefaultsUseTheStandardPort(bool demo, string host)
	{
		using var adapter = new OkexMessageAdapter(new IncrementalIdGenerator()) { IsDemo = demo };

		AreEqual($"wss://{host}/ws/v5/public", adapter.WebSocketAddressPublic);
		AreEqual($"wss://{host}/ws/v5/private", adapter.WebSocketAddressPrivate);
		AreEqual($"wss://{host}/ws/v5/business", adapter.WebSocketAddressBusiness);
	}

	[TestMethod]
	[DataRow(false, "ws.okx.com", "")]
	[DataRow(true, "wspap.okx.com", "?brokerId=9999")]
	[DataRow(true, "wspap.okx.com", "?brokerId=1234&next=example:8443&state=%7Ea%2Fb")]
	public async Task SavedWebSocketAddressesLoseOnlyTheRetiredPort(bool demo, string host, string query)
	{
		using var adapter = new OkexMessageAdapter(new IncrementalIdGenerator());
		var storage = new SettingsStorage();
		storage.SetValue(nameof(adapter.IsDemo), demo);
		storage.SetValue(nameof(adapter.WebSocketAddressPublic), $"wss://{host}:8443/ws/v5/public{query}");
		storage.SetValue(nameof(adapter.WebSocketAddressPrivate), $"wss://{host}:8443/ws/v5/private{query}");
		storage.SetValue(nameof(adapter.WebSocketAddressBusiness), $"wss://{host}:8443/ws/v5/business{query}");

		await adapter.LoadAsync(storage, CancellationToken);
		await adapter.SaveAsync(storage, CancellationToken);

		AreEqual($"wss://{host}/ws/v5/public{query}", storage.GetValue<string>(nameof(adapter.WebSocketAddressPublic)));
		AreEqual($"wss://{host}/ws/v5/private{query}", storage.GetValue<string>(nameof(adapter.WebSocketAddressPrivate)));
		AreEqual($"wss://{host}/ws/v5/business{query}", storage.GetValue<string>(nameof(adapter.WebSocketAddressBusiness)));
	}

	[TestMethod]
	public async Task SavedCustomWebSocketAddressesStayIntact()
	{
		const string proxy = "wss://ws.okx.com.proxy.test:8443/ws/v5/public";
		const string customPort = "wss://ws.okx.com:9443/ws/v5/private";
		const string customPath = "wss://wspap.okx.com:8443/custom?brokerId=1234";
		using var adapter = new OkexMessageAdapter(new IncrementalIdGenerator());
		var storage = new SettingsStorage();
		storage.SetValue(nameof(adapter.WebSocketAddressPublic), proxy);
		storage.SetValue(nameof(adapter.WebSocketAddressPrivate), customPort);
		storage.SetValue(nameof(adapter.WebSocketAddressBusiness), customPath);

		await adapter.LoadAsync(storage, CancellationToken);

		AreEqual(proxy, adapter.WebSocketAddressPublic);
		AreEqual(customPort, adapter.WebSocketAddressPrivate);
		AreEqual(customPath, adapter.WebSocketAddressBusiness);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" ")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task InstrumentFamiliesWithoutAnInstrumentIdAreNotSecurities(string placeholderId)
	{
		var response = JsonConvert.SerializeObject(new
		{
			code = "0",
			data = new[]
			{
				new { instId = placeholderId, instType = "FUTURES", instFamily = "IBM-USD_UM_XPERP", state = "preopen" },
				new { instId = "BTC-USDT-261225", instType = "FUTURES", instFamily = "BTC-USDT", state = "live" },
			},
		});
		await using var server = new HistoryHttpServer(() => response, CancellationToken);
		using var auth = new Okex.Native.Authenticator(null, null, null, false);
		using var client = new Okex.Native.HttpClient(server.Address.ToString().TrimEnd('/'), auth);

		var instruments = (await client.GetInstrumentsAsync("FUTURES", false, null, CancellationToken)).ToArray();

		AreEqual(1, instruments.Length);
		AreEqual("BTC-USDT-261225", instruments[0].Id);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new OkexMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USDT",
		BoardCode = BoardCodes.Okex,
	};
}
