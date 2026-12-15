namespace StockSharp.Connectors.Tests;

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Polymarket;
using StockSharp.Polymarket.Native;

/// <summary>
/// Polymarket publishes market data without credentials.
/// </summary>
[TestClass]
public class PolymarketMarketDataTests : LiveMarketDataTestBase
{
	private string _candleSecurityCode;

	/// <summary>Choose an active outcome with recent observations in the Data API.</summary>
	[TestInitialize]
	public async Task SelectOutcomeWithRecentPricesAsync()
	{
		if (TestContext.TestName != nameof(Candles))
			return;

		// An active order book does not imply that this outcome has recent price history.
		using var adapter = (PolymarketMessageAdapter)CreateAdapter();
		using var client = new PolymarketRestClient(adapter.ClobEndpoint, adapter.DataEndpoint, new(null, null, null, null));
		var candidates = client.GetMarketsAsync(CancellationToken)
			.Where(m => m is
			{
				IsActive: true, IsClosed: false, IsArchived: false,
				IsAcceptingOrders: true, IsOrderBookEnabled: true,
				Tokens: [{ Price: > 0 and < 1 }, ..],
			})
			.Take(5);
		var to = DateTime.UtcNow;
		var from = to - CandleTimeFrame.Multiply(CandlesDepth);

		await foreach (var market in candidates)
		{
			var token = market.Tokens[0];
			var prices = await client.GetPriceHistoryAsync(token.TokenId, from, to, CandleTimeFrame, CancellationToken);
			if (prices.Length == 0)
				continue;

			_candleSecurityCode = PolymarketExtensions.ToSecurityCode(market.MarketSlug, token.Outcome, token.TokenId);
			TestContext.WriteLine($"Selected {_candleSecurityCode} with {prices.Length} recent price observations.");
			return;
		}

		Fail($"No Polymarket price history for the sampled outcomes between {from:O} and {to:O}.");
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task MarketLookupReadsOnlyRequiredCompressedPages(int count)
	{
		var requests = 0;
		await using var server = new HistoryHttpServer(() =>
		{
			var json = ++requests == 1
				? """{"data":[{"market_slug":"first"}],"next_cursor":"page+2="}"""
				: """{"data":[{"market_slug":"last"}],"next_cursor":"LTE="}""";
			using var body = new MemoryStream();
			using (var gzip = new GZipStream(body, CompressionMode.Compress, true))
				gzip.Write(Encoding.UTF8.GetBytes(json));
			var content = new ByteArrayContent(body.ToArray());
			content.Headers.ContentEncoding.Add("gzip");
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
		}, CancellationToken);

		using var client = new PolymarketRestClient("https://clob.test", "https://data.test", new(null, null, null, null));
		var field = typeof(PolymarketRestClient).GetField("_clobClient", BindingFlags.Instance | BindingFlags.NonPublic);
		((HttpClient)field.GetValue(client)).BaseAddress = server.Address;
		var markets = await client.GetMarketsAsync(CancellationToken).Take(count).ToArrayAsync(CancellationToken);

		AreEqual(count, requests);
		AreEqual(count, markets.Length);
		AreEqual("first", markets[0].MarketSlug);
		if (count == 2)
		{
			AreEqual("last", markets[1].MarketSlug);
			AreEqual("/sampling-markets?next_cursor=page%2B2%3D", server.RequestTarget);
		}
		IsTrue(server.RequestHeaders["Accept-Encoding"].Contains("gzip"));
	}

	/// <summary>Verify the Data API request, continuation and inclusive boundary across two windows.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task PriceHistoryFollowsCursorsAndSplitsLongRanges()
	{
		using var client = new PolymarketRestClient("https://clob.test", "https://data.test", new(null, null, null, null));
		var count = 0;

		HttpClient Transport(string host) => new(new HistoryHttpHandler(request =>
		{
			AreEqual("data.test", request.RequestUri.Host);
			AreEqual("/v2/prices-history", request.RequestUri.AbsolutePath);
			var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
			AreEqual("123", query["token_id"]);
			AreEqual("300", query["bucket_seconds"]);
			AreEqual(count < 2 ? "1704067200" : "1705363200", query["start"]);
			AreEqual(count < 2 ? "1705363200" : "1705363501", query["end"]);
			AreEqual(count == 1 ? "page+2=" : null, query["cursor"]);

			var json = count++ switch
			{
				0 => """{"data":[{"timestamp":1704067200,"price":0.41}],"pagination":{"has_more":true,"next_cursor":"page+2="}}""",
				1 => """{"data":[{"timestamp":1704067500,"price":0.42}],"pagination":{"has_more":false}}""",
				2 => """{"data":[{"timestamp":1705363500,"price":0.43}],"pagination":{"has_more":false}}""",
				_ => throw new InvalidOperationException("Unexpected price history request."),
			};
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
		})) { BaseAddress = new Uri(host) };

		HistoryHttpHandler.ReplaceClient(client, Transport("https://clob.test"), "_clobClient");
		HistoryHttpHandler.ReplaceClient(client, Transport("https://data.test"), "_dataClient");

		var from = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var result = await client.GetPriceHistoryAsync("123", from, from.AddDays(15).AddMinutes(5),
			TimeSpan.FromMinutes(5), CancellationToken);

		AreEqual(3, result.Length);
		AreEqual(1704067200L, result[0].Timestamp);
		AreEqual(0.42m, result[1].Price);
		AreEqual(0.43m, result[2].Price);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new PolymarketMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = _candleSecurityCode ?? "will-the-democrats-win-the-2028-us-presidential-election:yes",
		BoardCode = BoardCodes.Polymarket,
	};

	// the book and its price_change stream update every few seconds, but a tick is only
	// produced by a last_trade_price event, and an outcome that settles years from now is
	// actually traded far too rarely for a bounded wait - the market codes of the outcomes
	// that do trade constantly (the five minute crypto markets) live for five minutes and
	// cannot be named here
	/// <inheritdoc />
	protected override DataType[] SkippedDataTypes => [DataType.Ticks];
}
