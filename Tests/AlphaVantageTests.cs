namespace StockSharp.Connectors.Tests;

using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Net;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.AlphaVantage;
using StockSharp.AlphaVantage.Native;
using StockSharp.Messages;

/// <summary>
/// Tests for the AlphaVantage connector.
/// </summary>
[TestClass]
[CLSCompliant(false)]
[DoNotParallelize]
public class AlphaVantageTests : HistoryTestBase
{
	[TestMethod]
	[DataRow(SecurityTypes.Stock, 10080, "2025-07-18", "2025-07-14")]
	[DataRow(SecurityTypes.Stock, 43200, "2025-07-31", "2025-07-01")]
	[DataRow(SecurityTypes.CryptoCurrency, 10080, "2025-07-20", "2025-07-14")]
	[DataRow(SecurityTypes.CryptoCurrency, 43200, "2025-07-31", "2025-07-01")]
	[DataRow(SecurityTypes.Stock, 1440, "2025-07-18", "2025-07-18")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task CandleOpenTimeUsesTheBeginningOfItsPeriod(SecurityTypes securityType, int minutes, string responseDate, string expectedDate)
	{
		await using var server = new HistoryHttpServer(() =>
			"{\"Time Series\":{\"" + responseDate + "\":{\"1. open\":\"1\",\"2. high\":\"3\",\"3. low\":\"0.5\",\"4. close\":\"2\",\"5. volume\":\"10\"}}}", CancellationToken);
		var adapter = CreateAdapter<AlphaVantageMessageAdapter>(a =>
		{
			a.QueryEndpoint = server.Address.ToString();
			a.Token = "test-key".Secure();
			a.IterationInterval = TimeSpan.Zero;
		});
		var timeFrame = TimeSpan.FromMinutes(minutes);
		var expected = expectedDate.ToDateTime("yyyy-MM-dd").UtcKind();
		var securityId = new SecurityId
		{
			SecurityCode = securityType == SecurityTypes.CryptoCurrency ? "BTC/USD" : "AAPL",
			BoardCode = BoardCodes.AlphaVantage,
		};
		var count = 0;
		await foreach (var candle in DownloadCandles(adapter, securityId, timeFrame, expected,
			expected + timeFrame - TimeSpan.FromTicks(1), count: 1, secType: securityType).WithCancellation(CancellationToken))
		{
			AreEqual(expected, candle.OpenTime);
			AreEqual(2m, candle.ClosePrice);
			count++;
		}

		AreEqual(1, count);
	}

	[TestMethod]
	[DataRow("Information")]
	[DataRow("Note")]
	[DataRow("Error Message")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task LookupReportsApiErrors(string field)
	{
		const string token = "test-api-key";
		await using var server = new HistoryHttpServer(() => $"{{\"{field}\":\"Request limit reached. API key {token}.\"}}", CancellationToken);
		using var client = new AlphaClient(server.Address.ToString(), TimeSpan.FromSeconds(1));
		var error = await ThrowsAsync<InvalidOperationException>(async () =>
			await client.Lookup("AAPL", token.Secure(), CancellationToken));
		IsTrue(error.Message.Contains("Request limit reached."));
		IsFalse(error.Message.Contains(token, StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task OnlyAnExplicitDailyQuotaBlocksLiveChecks()
	{
		const string token = "test-api-key";
		var message = $"We have detected your API key as {token} and our standard API rate limit is 25 requests per day.";
		await using var server = new HistoryHttpServer(() => $"{{\"Information\":\"{message}\"}}", CancellationToken);
		using var client = new AlphaClient(server.Address.ToString(), TimeSpan.Zero);

		Task Lookup() => WithDailyQuota(async () => await client.Lookup("AAPL", token.Secure(), CancellationToken));

		await ThrowsAsync<AssertInconclusiveException>(Lookup);
		message = "Invalid API key.";
		await ThrowsAsync<InvalidOperationException>(Lookup);
		message = "Rate limit is 5 requests per minute.";
		await ThrowsAsync<InvalidOperationException>(Lookup);
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task HttpErrorDoesNotExposeApiKey()
	{
		const string token = "test-api-key";
		await using var server = new HistoryHttpServer(() => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
		{
			Content = new StringContent($"Request limit reached. API key {token}."),
		}, CancellationToken);
		using var client = new AlphaClient(server.Address.ToString(), TimeSpan.Zero);
		var error = await ThrowsAsync<RestSharpException>(async () =>
			await client.Lookup("AAPL", token.Secure(), CancellationToken));
		AreEqual(HttpStatusCode.TooManyRequests, error.Response.StatusCode);
		IsTrue(error.Message.Contains("Request limit reached."));
		IsFalse(error.Message.Contains(token, StringComparison.Ordinal));
		IsFalse(error.Response.Content.Contains(token, StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task RequestsFromDifferentClientsAreSpaced()
	{
		var timer = Stopwatch.StartNew();
		TimeSpan? lastRequest = null;
		var interval = TimeSpan.MaxValue;
		await using var server = new HistoryHttpServer(() =>
		{
			if (lastRequest is { } last)
				interval = timer.Elapsed - last;
			lastRequest = timer.Elapsed;
			return "{\"bestMatches\":[]}";
		}, CancellationToken);
		using var first = new AlphaClient(server.Address.ToString(), TimeSpan.FromSeconds(1));
		using var second = new AlphaClient(server.Address.ToString(), TimeSpan.FromSeconds(1));
		await first.Lookup("AAPL", "test-key".Secure(), CancellationToken);
		await second.Lookup("AAPL", "test-key".Secure(), CancellationToken);
		IsTrue(interval >= TimeSpan.FromSeconds(1), $"Requests were only {interval} apart.");
	}

	private static async Task WithDailyQuota(Func<Task> check)
	{
		try
		{
			await check();
		}
		catch (InvalidOperationException ex) when (
			ex.Message.Contains("our standard API rate limit is ", StringComparison.OrdinalIgnoreCase)
			&& ex.Message.Contains(" requests per day", StringComparison.OrdinalIgnoreCase))
		{
			Inconclusive("The Alpha Vantage API key has exhausted its daily request quota.");
		}
	}

	// The token comes from the environment. A machine without the variable reports the tests
	// inconclusive rather than failing them on a null token.
	private static IMessageAdapter CreateAlphaVantage()
	{
		var token = Env("ALPHAVANTAGE_TOKEN");

		if (token.IsEmpty())
			Inconclusive("ALPHAVANTAGE_TOKEN is not set.");

		return CreateAdapter<AlphaVantageMessageAdapter>(a => a.Token = token.Secure());
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageLookupMulti()
		=> WithDailyQuota(async () =>
		{
			SkipUnlessLive();

			var counter = 0;
			await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityId = new() { SecurityCode = "A" }, SecurityTypes = [SecurityTypes.Stock, SecurityTypes.Currency] }).WithCancellation(CancellationToken))
				counter++;
			IsLess(counter, 40);
			IsGreater(counter, 20);

			counter = 0;
			await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityTypes = [SecurityTypes.Stock, SecurityTypes.Currency] }).WithCancellation(CancellationToken))
				counter++;
			IsGreater(counter, 100);
		});

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageLookupAapl()
		=> WithDailyQuota(async () =>
		{
			SkipUnlessLive();

			var counter = 0;
			await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityId = new() { SecurityCode = "AAPL" } }).WithCancellation(CancellationToken))
				counter++;
			IsGreater(counter, 3);
		});

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageLookupApplLimit()
		=> WithDailyQuota(async () =>
		{
			SkipUnlessLive();

			const int count = 1;

			var counter = 0;
			await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityId = new() { SecurityCode = "AAPL" }, Count = count }).WithCancellation(CancellationToken))
				counter++;
			AreEqual(count, counter);
		});

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task AlphaVantageLookupCrypto()
	{
		SkipUnlessLive();

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityType = SecurityTypes.CryptoCurrency }).WithCancellation(CancellationToken))
			counter++;
		IsGreater(counter, 500);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task AlphaVantageLookupCryptoLimit()
	{
		SkipUnlessLive();

		const int count = 10;

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityType = SecurityTypes.CryptoCurrency, Count = count }).WithCancellation(CancellationToken))
			counter++;
		AreEqual(count, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task AlphaVantageLookupFX()
	{
		SkipUnlessLive();

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityType = SecurityTypes.Currency }).WithCancellation(CancellationToken))
			counter++;
		IsGreater(counter, 100);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public async Task AlphaVantageLookupFXLimit()
	{
		SkipUnlessLive();

		const int count = 10;

		var counter = 0;
		await foreach (var _ in DownloadSecurities(CreateAlphaVantage(), new() { SecurityType = SecurityTypes.Currency, Count = count }).WithCancellation(CancellationToken))
			counter++;
		AreEqual(count, counter);
	}

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1440)]
	[DataRow(10080)]
	[DataRow(43200)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageCandlesAapl(int minutes)
		=> CheckCandles("AAPL", SecurityTypes.Stock, minutes);

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1440)]
	[DataRow(10080)]
	[DataRow(43200)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageCandlesCrypto(int minutes)
		=> CheckCandles("BTC/USD", SecurityTypes.CryptoCurrency, minutes);

	[TestMethod]
	[TestCategory("Integration")]
	[DataRow(1440)]
	[DataRow(10080)]
	[DataRow(43200)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageCandlesFX(int minutes)
		=> CheckCandles("EUR/USD", SecurityTypes.Currency, minutes);

	[TestMethod]
	[TestCategory("Integration")]
	[TestCategory("Paid")]
	[DataRow(1)]
	[DataRow(5)]
	[DataRow(15)]
	[DataRow(30)]
	[DataRow(60)]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task AlphaVantageIntradayCandlesAapl(int minutes)
	{
		SkipUnlessLive();

		if (!Env("ALPHAVANTAGE_PAID_TESTS").EqualsIgnoreCase("1"))
			Inconclusive("Intraday stock history requires a paid Alpha Vantage plan. Set ALPHAVANTAGE_PAID_TESTS=1 when it is available.");

		return CheckCandles("AAPL", SecurityTypes.Stock, minutes);
	}

	private Task CheckCandles(string symbol, SecurityTypes securityType, int minutes)
		=> WithDailyQuota(async () =>
		{
			SkipUnlessLive();

			var now = DateTime.UtcNow;
			var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
			var from = month.AddMonths(-4);
			var to = month.AddTicks(-1);
			var securityId = $"{symbol}@{BoardCodes.AlphaVantage}".ToSecurityId();
			var timeFrame = TimeSpan.FromMinutes(minutes);
			var lastTime = ResetTimeOrder();
			var count = 0;

			await foreach (var candle in DownloadCandles(CreateAlphaVantage(), securityId, timeFrame,
				from, to, count: 2, secType: securityType).WithCancellation(CancellationToken))
			{
				Validate(candle, securityId, from, to, ref lastTime);
				AreEqual(timeFrame.TimeFrame(), candle.DataType);
				AreEqual(CandleStates.Finished, candle.State);
				count++;
			}

			AreEqual(2, count);
		});
}
