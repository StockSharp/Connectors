namespace StockSharp.Connectors.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Moq;
using Moq.Protected;

using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class LiveMarketDataValidationTests : BaseTestClass
{
	[TestMethod]
	[DataRow("Level1")]
	[DataRow("OrderBook")]
	[DataRow("Ticks")]
	[DataRow("Candles")]
	public async Task ExplicitlyExcludedDataDoesNotOpenAConnection(string operation)
	{
		var fixture = new ExcludedDataFixture();
		await ThrowsAsync<AssertInconclusiveException>(() => operation switch
		{
			"Level1" => fixture.Level1(),
			"OrderBook" => fixture.OrderBook(),
			"Ticks" => fixture.Ticks(),
			"Candles" => fixture.Candles(),
			_ => throw new ArgumentOutOfRangeException(nameof(operation)),
		});
	}

	private sealed class ExcludedDataFixture : LiveMarketDataTestBase
	{
		protected override SecurityId TestSecurityId => default;
		protected override DataType[] SkippedDataTypes => [DataType.Level1, DataType.MarketDepth, DataType.Ticks, DataType.CandleTimeFrame];
		protected override MessageAdapter CreateAdapter() => throw new InvalidOperationException("An excluded data type must not create an adapter.");
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task FilteredLookupPreservesTheRequestAndTheCallerMessage()
	{
		var lookup = new SecurityLookupMessage
		{
			TransactionId = 42,
			SecurityId = new() { SecurityCode = "AAPL", BoardCode = "DXFEED" },
			Count = 1,
		};
		await using var harness = new MarketDataTestHarness(new LookupAdapter());
		await harness.ConnectAsync(TimeSpan.FromSeconds(2), CancellationToken);

		var result = await harness.LookupSecuritiesAsync(lookup, 2, TimeSpan.FromSeconds(2), CancellationToken);

		AreEqual(1, result.Securities.Length);
		AreEqual(lookup.SecurityId, result.Securities[0].SecurityId);
		IsTrue(result.IsComplete);
		AreEqual(42L, lookup.TransactionId);
		AreEqual(1L, lookup.Count);
	}

	private sealed class LookupAdapter : MessageAdapter
	{
		public LookupAdapter() : base(new IncrementalIdGenerator())
		{
			this.AddMarketDataSupport();
		}

		protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage message, CancellationToken cancellationToken)
		{
			if (message.SecurityId.SecurityCode == "AAPL" && message.Count == 1)
				await SendOutMessageAsync(new SecurityMessage
				{
					SecurityId = message.SecurityId,
					OriginalTransactionId = message.TransactionId,
				}, cancellationToken);
			await SendSubscriptionResultAsync(message, cancellationToken);
		}
	}

	[TestMethod]
	public void RejectsWrongChangeTypesBeforeReadingMarketData()
	{
		var fixture = new KucoinTests();
		var level1 = new Level1ChangeMessage();
		level1.Changes[Level1Fields.Volume] = 12L;
		Throws<AssertFailedException>(() => fixture.CheckData(new MarketDataResult<Level1ChangeMessage>(1, null, level1), "level1"));
		level1.Changes[Level1Fields.Volume] = 12.5m;
		level1.Changes[Level1Fields.TradesCount] = 3;
		fixture.CheckData(new MarketDataResult<Level1ChangeMessage>(1, null, level1), "level1");

		var position = new PositionChangeMessage();
		position.Changes[PositionChangeTypes.CurrentValue] = 0;
		Throws<AssertFailedException>(() => fixture.CheckData(new MarketDataResult<PositionChangeMessage>(1, null, position), "position"));
		position.Changes[PositionChangeTypes.CurrentValue] = 0m;
		fixture.CheckData(new MarketDataResult<PositionChangeMessage>(1, null, position), "position");
	}

	[TestMethod]
	public void MissingDataNamesTheConnector()
	{
		var error = Throws<AssertFailedException>(() => new KucoinTests()
			.CheckData(new MarketDataResult<ExecutionMessage>(1, null, null), "ticks"));

		IsTrue(error.Message.Contains(nameof(KucoinTests)), error.Message);
	}

	[TestMethod]
	[DataRow("connect")]
	[DataRow("lookup")]
	[DataRow("data")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ReportedFailuresRetainTheOriginalThrowSite(string operation)
	{
		var expected = CreateVenueError();
		Exception actual;
		if (operation == "data")
			actual = ThrowsExactly<InvalidOperationException>(() => new KucoinTests()
				.CheckData(new MarketDataResult<ExecutionMessage>(1, expected, null), "ticks"));
		else
		{
			await using var harness = new MarketDataTestHarness(new FailureAdapter(operation, expected));
			actual = await ThrowsAsync<InvalidOperationException>(async () =>
			{
				await harness.ConnectAsync(TimeSpan.FromSeconds(2), CancellationToken);
				if (operation == "lookup")
					await harness.LookupSecuritiesAsync(new(), 1, TimeSpan.FromSeconds(2), CancellationToken);
			});
		}

		AreEqual(expected, actual);
		IsTrue(actual.StackTrace.Contains(nameof(CreateVenueError)), "The reported error lost the original failure location.");
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static Exception CreateVenueError()
	{
		try
		{
			throw new InvalidOperationException("The venue rejected the request.");
		}
		catch (Exception error)
		{
			return error;
		}
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task AConnectionFailureIncludesErrorsReportedBeforeTheFinalReply()
	{
		var expected = CreateVenueError();
		var diagnostic = new InvalidOperationException("The streaming receiver failed.");
		await using var harness = new MarketDataTestHarness(new FailureAdapter("connect", expected, diagnostic));

		var error = await ThrowsAsync<AggregateException>(() => harness.ConnectAsync(TimeSpan.FromSeconds(2), CancellationToken));

		AreEqual(2, error.InnerExceptions.Count);
		AreEqual(expected, error.InnerExceptions[0]);
		AreEqual(diagnostic, error.InnerExceptions[1]);
	}

	private sealed class FailureAdapter(string operation, Exception error, Exception diagnostic = null) : MessageAdapter(new IncrementalIdGenerator())
	{
		protected override async ValueTask ConnectAsync(ConnectMessage message, CancellationToken cancellationToken)
		{
			if (diagnostic is not null)
				await SendOutErrorAsync(diagnostic, cancellationToken);
			await SendOutMessageAsync(new ConnectMessage { Error = operation == "connect" ? error : null }, cancellationToken);
		}

		protected override ValueTask SecurityLookupAsync(SecurityLookupMessage message, CancellationToken cancellationToken)
			=> SendSubscriptionReplyAsync(message.TransactionId, cancellationToken, error);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	[DataRow(HttpStatusCode.Forbidden, "<!doctype html><title>403</title>403 Forbidden", true)]
	[DataRow(HttpStatusCode.Forbidden, "{\"message\":\"Access denied\"}", false)]
	[DataRow(HttpStatusCode.NotFound, "<!doctype html><title>404</title>", false)]
	public async Task OnlyHtmlAccessDenialsRestrictPublicRestFeeds(HttpStatusCode status, string body, bool restricted)
	{
		var error = new HttpRequestException(body, null, status);
		await CheckConnection<OrderlyNetworkMarketDataTests, HttpRequestException>(error, restricted);
		await CheckConnection<WooXMarketDataTests, HttpRequestException>(error, restricted);
		await CheckConnection<KucoinTests, HttpRequestException>(error, false);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	[DataRow(403, true)]
	[DataRow(401, false)]
	[DataRow(404, false)]
	public async Task WooXOnlyReportsForbiddenWebSocketUpgradesAsRestricted(int status, bool restricted)
	{
		var error = new WebSocketException(WebSocketError.NotAWebSocket, $"The server returned status code '{status}' when status code '101' was expected.");
		await CheckConnection<WooXMarketDataTests, WebSocketException>(error, restricted);
		await CheckConnection<OrderlyNetworkMarketDataTests, WebSocketException>(error, false);
	}

	private async Task CheckConnection<TFixture, TError>(TError error, bool restricted)
		where TFixture : LiveMarketDataTestBase
		where TError : Exception
	{
		var fixture = new Mock<TFixture> { CallBase = true };
		fixture.Protected().Setup<MessageAdapter>("CreateAdapter").Returns(new FailureAdapter("connect", error));
		fixture.Object.TestContext = TestContext;

		if (restricted && Env(LiveTestAccess.RegionalOptInVariable) != "1")
			await ThrowsAsync<AssertInconclusiveException>(fixture.Object.Securities);
		else
			AreEqual(error, await ThrowsAsync<TError>(fixture.Object.Securities));
	}

	[TestMethod]
	public void ARejectedAdvertisedSubscriptionFailsInsteadOfBeingSkipped()
	{
		var expected = new NotSupportedException("The venue rejected a supported subscription.");
		var actual = ThrowsExactly<NotSupportedException>(() => new KucoinTests()
			.CheckData(new MarketDataResult<ExecutionMessage>(1, expected, null), "ticks"));

		AreEqual(expected, actual);
	}
}
