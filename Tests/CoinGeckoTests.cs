namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.CoinGecko;
using StockSharp.CoinGecko.Native;
using StockSharp.Messages;

/// <summary>
/// CoinGecko public REST access and plan-specific credentials.
/// </summary>
[TestClass]
[CLSCompliant(false)]
public class CoinGeckoTests : HistoryTestBase
{
	[TestMethod]
	[DataRow(CoinGeckoApiTiers.Demo, null, null)]
	[DataRow(CoinGeckoApiTiers.Demo, "test-demo", "x-cg-demo-api-key")]
	[DataRow(CoinGeckoApiTiers.Pro, "test-pro", "x-cg-pro-api-key")]
	public void OnlySendTheConfiguredApiKey(CoinGeckoApiTiers tier, string token, string expectedHeader)
	{
		using var client = new CoinGeckoRestClient("https://prices.example.test/api/v3", tier, token?.Secure(), TimeSpan.Zero);
		var transport = (HttpClient)typeof(CoinGeckoRestClient).GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(client);
		var headers = transport.DefaultRequestHeaders.Where(h => h.Key.StartsWith("x-cg-", StringComparison.OrdinalIgnoreCase)).ToArray();
		Assert.AreEqual(expectedHeader == null ? 0 : 1, headers.Length);

		if (expectedHeader != null)
		{
			Assert.AreEqual(expectedHeader, headers[0].Key);
			Assert.AreEqual(token, headers[0].Value.Single());
		}
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RestAndSocketUseNoAdapterHeartbeat()
	{
		using var adapter = new CoinGeckoMessageAdapter(new IncrementalIdGenerator());
		AreEqual(TimeSpan.Zero, adapter.HeartbeatInterval);

		// Older profiles scheduled TimeMessage even though the adapter has no time handler.
		adapter.HeartbeatInterval = TimeSpan.FromSeconds(20);
		var settings = new SettingsStorage();
		await adapter.SaveAsync(settings, CancellationToken);
		await adapter.LoadAsync(settings, CancellationToken);
		AreEqual(TimeSpan.Zero, adapter.HeartbeatInterval);
	}

	[TestMethod]
	public void ProStillRequiresCredentials()
	{
		Assert.Throws<ArgumentNullException>(() =>
			new CoinGeckoRestClient("https://prices.example.test/api/v3", CoinGeckoApiTiers.Pro, null, TimeSpan.Zero));
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task PublicBitcoinSnapshotWithoutApiKey()
	{
		SkipUnlessLive();
		await using var harness = new MarketDataTestHarness(new CoinGeckoMessageAdapter(new IncrementalIdGenerator()));
		// A single Retry-After can consume 30 seconds before the next request.
		var timeout = TimeSpan.FromSeconds(60);
		await harness.ConnectAsync(timeout, CancellationToken);
		var result = await harness.LookupSecuritiesAsync(new SecurityLookupMessage
		{
			SecurityId = new SecurityId { SecurityCode = "bitcoin", BoardCode = BoardCodes.CoinGecko },
		}, 5000, timeout, CancellationToken);
		var btc = result.Securities.Single(s => (s.SecurityId.Native as string)?.Split('|')[1] == "bitcoin");
		Assert.AreEqual("BTC/USD", btc.SecurityId.SecurityCode);
		var quote = await harness.SubscribeAsync<Level1ChangeMessage>(DataType.Level1, btc.SecurityId,
			m => m.Count = 1, _ => true, timeout, CancellationToken);
		Assert.IsNull(quote.Error);
		Assert.IsNotNull(quote.Data);
		Assert.IsTrue((decimal)quote.Data.Changes[Level1Fields.LastTradePrice] > 0);
		await harness.DisconnectAsync(timeout, CancellationToken);
	}
}
