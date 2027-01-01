namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Tpex;
using StockSharp.Tpex.Native;
using StockSharp.Messages;

/// <summary>Anonymous market data checks for Tpex.</summary>
[TestClass]
public class TpexTests : LiveMarketDataTestBase
{
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task SnapshotRetriesTransientConnectionFailures(bool connectTimeout)
	{
		var quoteRequests = 0;
		using var client = new TpexRestClient(new("https://tpex.example.test"), new HistoryHttpHandler(request =>
		{
			if (request.RequestUri.AbsolutePath == "/openapi/v1/tpex_mainboard_daily_close_quotes")
			{
				if (++quoteRequests == 1)
				{
					if (connectTimeout)
						throw new TaskCanceledException("Connection timed out.", new TimeoutException());

					return new((HttpStatusCode)525) { Content = new StringContent("error code: 525") };
				}

				return new(HttpStatusCode.OK) { Content = new StringContent("""[{"SecuritiesCompanyCode":"6488","Close":"123"}]""") };
			}

			AreEqual("/openapi/v1/mopsfin_t187ap03_O", request.RequestUri.AbsolutePath);
			return new(HttpStatusCode.OK) { Content = new StringContent("[]") };
		}));

		var snapshot = await client.GetSnapshot(TpexMarkets.Mainboard, false, TimeSpan.Zero, CancellationToken);

		AreEqual(2, quoteRequests);
		var quote = snapshot.MainboardPrices.Single();
		AreEqual("6488", quote.Code);
		AreEqual("123", quote.Close);
	}

	/// <summary>Checks TPEx valuation retries and propagation of a persistent HTTP 520.</summary>
	/// <param name="recovers">Whether the next valuation request succeeds.</param>
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task ValuationRequestsRetryHttp520WithinTheRequestLimit(bool recovers)
	{
		var requests = 0;
		using var client = new TpexRestClient(new("https://tpex.example.test"), new HistoryHttpHandler(request =>
		{
			if (request.RequestUri.AbsolutePath != "/openapi/v1/tpex_mainboard_peratio_analysis")
				return new(HttpStatusCode.OK) { Content = new StringContent("[]") };

			if (++requests == 1 || !recovers)
			{
				var response = new HttpResponseMessage((HttpStatusCode)520) { Content = new StringContent("error code: 520") };
				response.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(10));
				return response;
			}

			return new(HttpStatusCode.OK)
			{
				Content = new StringContent("""[{"SecuritiesCompanyCode":"6488","PriceEarningRatio":"15.3"}]"""),
			};
		}));

		Task<TpexSnapshot> LoadAsync() => client.GetSnapshot(TpexMarkets.Mainboard, true, TimeSpan.Zero, CancellationToken);

		if (recovers)
		{
			var row = (await LoadAsync()).Valuations.Single();
			AreEqual(2, requests);
			AreEqual("6488", row.Code);
			AreEqual("15.3", row.PriceEarnings);
		}
		else
		{
			var error = await ThrowsAsync<HttpRequestException>(LoadAsync);
			AreEqual(4, requests);
			AreEqual((HttpStatusCode)520, error.StatusCode);
		}
	}

	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task SecurityCatalogUsesCompactQuotesWithoutLosingFullPriceData()
	{
		var fullQuoteRequests = 0;
		using var client = new TpexRestClient(new("https://tpex.example.test"), new HistoryHttpHandler(request =>
		{
			var path = request.RequestUri.AbsolutePath;
			var data = path switch
			{
				"/openapi/v1/tpex_mainboard_quotes" => """[{"SecuritiesCompanyCode":"00411A","Capitals":"469576000"}]""",
				"/openapi/v1/tpex_mainboard_daily_close_quotes" => """
					[{"SecuritiesCompanyCode":"00411A","Capitals":"469576000","Average":"8.07"},{"SecuritiesCompanyCode":"700001"}]
					""",
				"/openapi/v1/mopsfin_t187ap03_O" => "[]",
				_ => throw new InvalidOperationException($"Unexpected request to '{path}'."),
			};
			if (path == "/openapi/v1/tpex_mainboard_daily_close_quotes")
				fullQuoteRequests++;
			return new(HttpStatusCode.OK) { Content = new StringContent(data) };
		}));

		var cacheTimeout = TimeSpan.FromMinutes(5);
		var catalog = await client.GetSecurityCatalog(TpexMarkets.Mainboard, false, cacheTimeout, CancellationToken);
		AreEqual(0, fullQuoteRequests, "The ordinary catalog requested the full price feed.");
		var fund = catalog.GetAllProfiles(false).Single();
		AreEqual("00411A", fund.Code);
		AreEqual("469576000", fund.IssueSize);

		var prices = await client.GetSnapshot(TpexMarkets.Mainboard, false, cacheTimeout, CancellationToken);
		AreEqual("8.07", prices.MainboardPrices.Single(row => row.Code == fund.Code).Average);

		var withDerivatives = await client.GetSecurityCatalog(TpexMarkets.Mainboard, true, cacheTimeout, CancellationToken);
		IsTrue(withDerivatives.GetAllProfiles(true).Any(profile => profile.Code == "700001"));
		AreEqual(1, fullQuoteRequests);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new TpexMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "6488",
		Native = "6488",
		BoardCode = "TPEX",
	};

	// Both checks download the full company directory. Allow one uninterrupted download
	// within the three-minute host watchdog. The REST client retries individual requests.
	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(165000, CooperativeCancellation = true)]
	public override Task Securities() => base.Securities();

	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(165000, CooperativeCancellation = true)]
	public override Task Level1() => base.Level1();

	/// <inheritdoc />
	protected override TimeSpan SecuritiesTimeout => TimeSpan.FromSeconds(150);

	/// <inheritdoc />
	protected override TimeSpan DataTimeout
		=> TestContext?.TestName == nameof(Level1) ? SecuritiesTimeout : TimeSpan.FromSeconds(75);

	/// <inheritdoc />
	protected override int CandlesDepth => 7;
}
