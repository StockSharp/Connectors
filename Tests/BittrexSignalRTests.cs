namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Bittrex;
using StockSharp.Localization;
using StockSharp.Messages;

using ValidationException = System.ComponentModel.DataAnnotations.ValidationException;

using static SignalRTestServer;

[TestClass]
public class BittrexSignalRTests : BaseTestClass
{
	private static readonly SecurityId _security = new() { SecurityCode = "BTC/USD", BoardCode = BoardCodes.Bittrex };

	// The exchange is offline. Exercise the real ASP.NET Core client against a loopback hub.
	private sealed class FeedHub : Hub
	{
		public string GetAuthContext(string key)
			=> key == "test-key" ? "challenge" : throw new HubException("Unknown key.");

		public bool Authenticate(string key, string signature)
			=> key == "test-key" && signature == Convert.ToHexStringLower(HMACSHA512.HashData("secret"u8, "challenge"u8));

		public async Task<bool> SubscribeToSummaryDeltas()
		{
			await Clients.Caller.SendAsync("uS", Encode("""{"D":[{"M":"USD-BTC","B":42.25,"A":43,"V":0.123456789012345678,"T":1700000000000}]}"""));
			return true;
		}

		public string QueryExchangeState(string market)
			=> market switch
			{
				"USD-BTC" => Encode("""{"M":"USD-BTC","Z":[{"R":42,"Q":0.5}],"S":[]}"""),
				"USD-ETH" => Encode("""{"M":"USD-ETH","Z":[],"S":[]}"""),
				_ => throw new HubException("Unknown market."),
			};

		public bool SubscribeToExchangeDeltas(string market)
		{
			if (market == "USD-ETH" && Context.Items.TryAdd("rejected", true))
				return false;

			return Context.Items.TryAdd(market, true);
		}
	}

	private static string Encode(string json)
	{
		using var buffer = new MemoryStream();
		using (var zip = new DeflateStream(buffer, CompressionMode.Compress, leaveOpen: true))
			zip.Write(Encoding.UTF8.GetBytes(json));

		return Convert.ToBase64String(buffer.ToArray());
	}

	private static WebApplication CreateServer()
	{
		var app = Create();
		app.MapHub<FeedHub>("/feed");
		return app;
	}

	private static BittrexMessageAdapter CreateAdapter(WebApplication app)
		=> new(new IncrementalIdGenerator()) { SignalREndpoint = app.Urls.Single() + "/feed" };

	private Task<long> SubscribeAsync(MarketDataTestHarness harness, DataType type, SecurityId? security = null)
		=> harness.SubscribeOnlineAsync(new MarketDataMessage { SecurityId = security ?? _security, DataType2 = type }, CancellationToken);

	[TestMethod]
	public async Task PublicFeedDeliversSnapshotsAndDeltasAfterReconnect()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		var feed = app.Clients<FeedHub>().All;

		for (var i = 0; i < 2; i++)
		{
			await harness.ConnectAsync(Timeout, CancellationToken);
			var reader = harness.CreateReader();
			await SubscribeAsync(harness, DataType.Level1);
			var ticker = await reader.WaitAsync<Level1ChangeMessage>(null, Timeout, CancellationToken);
			AreEqual(_security, ticker.SecurityId);
			AreEqual(42.25m, (decimal)ticker.Changes[Level1Fields.BestBidPrice]);
			AreEqual(0.123456789012345678m, (decimal)ticker.Changes[Level1Fields.Volume]);

			await SubscribeAsync(harness, DataType.MarketDepth);
			var snapshot = await reader.WaitAsync<QuoteChangeMessage>(null, Timeout, CancellationToken);
			AreEqual(QuoteChangeStates.SnapshotComplete, snapshot.State);
			AreEqual(0.5m, snapshot.Bids.Single().Volume);
			await SubscribeAsync(harness, DataType.Ticks);

			await feed.SendAsync("uE", Encode("""{"M":"USD-BTC","Z":[{"R":42,"Q":0.125}],"f":[{"FI":17,"OT":"BUY","R":42,"Q":0.375}]}"""), CancellationToken);
			var delta = await reader.WaitAsync<QuoteChangeMessage>(null, Timeout, CancellationToken);
			AreEqual(QuoteChangeStates.Increment, delta.State);
			AreEqual(0.125m, delta.Bids.Single().Volume);
			var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
			AreEqual(_security, trade.SecurityId);
			AreEqual(17L, trade.TradeId);
			AreEqual(0.375m, trade.TradeVolume);

			await harness.DisconnectAsync(Timeout, CancellationToken);
		}

		AreEqual(0, harness.Errors.Length);
	}

	[TestMethod]
	public async Task MissingHubIsReportedBeforeConnecting()
	{
		var adapter = new BittrexMessageAdapter(new IncrementalIdGenerator());
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		var reader = harness.CreateReader();
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var response = await reader.WaitAsync<ConnectMessage>(null, Timeout, CancellationToken);
		IsTrue(response.Error is ValidationException, response.Error?.ToString());
		IsTrue(response.Error.Message.Contains(LocalizedStrings.SignalREndpoint), response.Error.Message);
	}

	[TestMethod]
	public async Task InvalidPayloadDoesNotStopTheFeed()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(Timeout, CancellationToken);
		await SubscribeAsync(harness, DataType.Ticks);

		var reader = harness.CreateReader();
		var feed = app.Clients<FeedHub>().All;
		await feed.SendAsync("uE", "invalid base64!", CancellationToken);
		var failure = await reader.WaitAsync<ErrorMessage>(null, Timeout, CancellationToken);
		IsTrue(failure.Error is FormatException, failure.Error?.ToString());

		await feed.SendAsync("uE", Encode("""{"M":"USD-BTC","f":[{"FI":18,"OT":"SELL","R":42,"Q":0.123456789012345678}]}"""), CancellationToken);
		var trade = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual(0.123456789012345678m, trade.TradeVolume);
	}

	[TestMethod]
	public async Task RejectedMarketSubscriptionCanBeRetried()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		await harness.ConnectAsync(Timeout, CancellationToken);
		var security = new SecurityId { SecurityCode = "ETH/USD", BoardCode = BoardCodes.Bittrex };

		await ThrowsAsync<InvalidOperationException>(() => SubscribeAsync(harness, DataType.MarketDepth, security));
		var reader = harness.CreateReader();
		await SubscribeAsync(harness, DataType.MarketDepth, security);

		var snapshot = await reader.WaitAsync<QuoteChangeMessage>(null, Timeout, CancellationToken);
		AreEqual(security, snapshot.SecurityId);
		AreEqual(QuoteChangeStates.SnapshotComplete, snapshot.State);
	}

	[TestMethod]
	public async Task RejectedSignatureAllowsRetryAndPrivateUpdates()
	{
		await using var app = CreateServer();
		await app.StartAsync(CancellationToken);
		var adapter = CreateAdapter(app);
		adapter.Key = "test-key".Secure();
		adapter.Secret = "incorrect".Secure();
		await using var harness = new MarketDataTestHarness(adapter);
		var reader = harness.CreateReader();
		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		var rejected = await reader.WaitAsync<ConnectMessage>(null, Timeout, CancellationToken);
		IsTrue(rejected.Error is UnauthorizedAccessException, rejected.Error?.ToString());

		adapter.Secret = "secret".Secure();
		await harness.ConnectAsync(Timeout, CancellationToken);
		var feed = app.Clients<FeedHub>().All;
		await feed.SendAsync("uB", Encode("""{"d":{"c":"BTC","a":0.125,"z":0.5}}"""), CancellationToken);
		var position = await reader.WaitAsync<PositionChangeMessage>(null, Timeout, CancellationToken);
		AreEqual("BTC", position.SecurityId.SecurityCode);
		AreEqual(0.125m, (decimal)position.Changes[PositionChangeTypes.CurrentValue]);

		await feed.SendAsync("uO", Encode("""{"TY":2,"o":{"E":"USD-BTC","OU":"order-1","OT":"LIMIT_BUY","Q":0.375,"q":0,"Y":1700000000000}}"""), CancellationToken);
		var order = await reader.WaitAsync<ExecutionMessage>(null, Timeout, CancellationToken);
		AreEqual("order-1", order.OrderStringId);
		AreEqual(OrderStates.Done, order.OrderState);
		AreEqual(0.375m, order.OrderVolume);
		await harness.DisconnectAsync(Timeout, CancellationToken);
	}
}
