namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Messages;

using BinanceHttpClient = StockSharp.Binance.Native.HttpClient;

[TestClass]
[DoNotParallelize]
public class BinanceDemoTradingTests : BaseTestClass
{
	private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

	[TestMethod]
	[TestCategory("Integration")]
	[TestCategory("BinanceDemoTrading")]
	[DataRow(BinanceSections.Spot)]
	[DataRow(BinanceSections.Futures)]
	[Timeout(100000, CooperativeCancellation = true)]
	public async Task LimitOrderCanBeRegisteredAndCanceled(BinanceSections section)
	{
		if (LiveTestAccess.GetLiveSkipReason(Env("STOCKSHARP_LIVE_TESTS")) is { } skipReason)
			Inconclusive(skipReason);

		if (Env("STOCKSHARP_LIVE_BINANCE_DEMO_TRADING") != "1")
			Inconclusive("Set STOCKSHARP_LIVE_BINANCE_DEMO_TRADING=1 to place a Binance Demo order.");

		var apiKey = Env("BINANCE_KEY");
		var apiSecret = Env("BINANCE_SECRET");
		IsFalse(string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret),
			"Set BINANCE_KEY and BINANCE_SECRET for Binance Demo trading.");

		using var key = apiKey.Secure();
		using var secret = apiSecret.Secure();
		var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator(), RequireDemoEndpoint)
		{
			IsDemo = true,
			Sections = [section],
			Key = key,
			Secret = secret,
			DemoHostRestSpot = "demo-api.binance.com",
			DemoHostWebSocketSpot = "demo-stream.binance.com",
			DemoHostRestFuture = "demo-fapi.binance.com",
			DemoHostWebSocketFuture = "demo-fstream.binance.com",
		};

		await using var harness = new MarketDataTestHarness(adapter);
		using var orders = new BinanceHttpClient(key, secret, true) { Parent = adapter };
		using var budget = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
		budget.CancelAfter(TimeSpan.FromSeconds(65));
		var token = budget.Token;
		await harness.ConnectAsync(_timeout, token);
		await orders.RefreshTimeDiff(token);

		var securityId = new SecurityId
		{
			SecurityCode = "BTCUSDT",
			BoardCode = section == BinanceSections.Spot ? BoardCodes.Binance : BoardCodes.BinanceFut,
		};
		var securities = await harness.LookupSecuritiesAsync(
			new SecurityLookupMessage { SecurityId = securityId },
			1, _timeout, token);
		var security = securities.Securities.Single();
		var priceStep = security.PriceStep.GetValueOrDefault();
		var volumeStep = security.VolumeStep.GetValueOrDefault();
		IsTrue(priceStep > 0 && volumeStep > 0, "Binance Demo did not report price and volume increments.");

		var quote = await harness.SubscribeAsync<Level1ChangeMessage>(
			DataType.Level1, securityId, null,
			m => m.Changes.TryGetValue(Level1Fields.BestBidPrice, out var bid) && (decimal)bid > 0,
			_timeout, token);
		if (quote.Error is not null)
			throw quote.Error;

		IsNotNull(quote.Data, "Binance Demo did not report the best bid.");
		var bestBid = (decimal)quote.Data.Changes[Level1Fields.BestBidPrice];
		var price = Math.Floor(bestBid * 0.99m / priceStep) * priceStep;
		var notional = Math.Max(10m, security.UnderlyingSecurityMinVolume.GetValueOrDefault() * 1.1m);
		var volume = Math.Ceiling(Math.Max(security.MinVolume.GetValueOrDefault(), notional / price) / volumeStep) * volumeStep;

		// Client order ids must be unique across runs sharing the same demo account.
		var registrationId = Random.Shared.NextInt64(1_000_000_000_000_000_000L, long.MaxValue - 2);
		var cancelId = registrationId + 1;
		long? orderId = null;
		var verified = false;

		ValueTask CancelAsync(long transactionId, CancellationToken cancellationToken)
			=> adapter.SendInMessageAsync(new OrderCancelMessage
			{
				TransactionId = transactionId,
				OriginalTransactionId = registrationId,
				SecurityId = securityId,
				OrderId = orderId,
			}, cancellationToken);

		try
		{
			var reader = harness.CreateReader();
			await adapter.SendInMessageAsync(new OrderRegisterMessage
			{
				TransactionId = registrationId,
				SecurityId = securityId,
				OrderType = OrderTypes.Limit,
				Side = Sides.Buy,
				Price = price,
				Volume = volume,
				PostOnly = true,
			}, token);

			var active = await reader.WaitAsync<ExecutionMessage>(
				m => m.OriginalTransactionId == registrationId && m.HasOrderInfo, _timeout, token);
			orderId = active.OrderId;
			if (active.Error is not null)
				throw active.Error;

			IsTrue(orderId is > 0, "Binance Demo did not assign an exchange order id.");
			AreEqual(OrderStates.Active, active.OrderState);
			AreEqual(volume, active.Balance);

			reader = harness.CreateReader();
			await CancelAsync(cancelId, token);

			var canceled = await reader.WaitAsync<ExecutionMessage>(
				m => (m.OrderId == orderId && m.OrderState == OrderStates.Done)
					|| (m.OriginalTransactionId == cancelId && m.Error is not null),
				_timeout, token);
			if (canceled.Error is not null)
				throw canceled.Error;

			AreEqual(volume, canceled.Balance);

			var history = await orders.GetRecentOrders(section, null, [securityId.SecurityCode], token);
			var closed = history.Single(o => o.Id == orderId);
			AreEqual("CANCELED", closed.Status);
			AreEqual(0d, closed.ExecutedQuantity);
			verified = true;
		}
		finally
		{
			if (!verified)
			{
				// The request may have reached the exchange even if its acknowledgement was lost.
				using var cleanup = new CancellationTokenSource(_timeout);
				await CancelAsync(registrationId + 2, cleanup.Token);
				var open = await orders.GetRecentOrders(section, null, null, cleanup.Token);
				IsFalse(open.Any(o => o.Id == orderId || o.ClientId?.EndsWith($"-{registrationId}", StringComparison.Ordinal) == true),
					$"Binance Demo order {registrationId} is still open after cleanup.");
			}
		}

		await harness.DisconnectAsync(_timeout, token);
	}

	private static Uri RequireDemoEndpoint(Uri endpoint)
		=> (endpoint.Scheme, endpoint.Host) is
			("https", "demo-api.binance.com" or "demo-fapi.binance.com") or
			("wss", "demo-ws-api.binance.com" or "demo-stream.binance.com" or "demo-fstream.binance.com") && endpoint.IsDefaultPort
				? endpoint
				: throw new InvalidOperationException("Binance Demo trading requires a demo endpoint.");
}
