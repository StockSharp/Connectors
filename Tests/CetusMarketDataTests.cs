namespace StockSharp.Connectors.Tests;

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Cetus;
using StockSharp.Cetus.Native;
using StockSharp.Cetus.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Cetus publishes market data without credentials.
/// </summary>
[TestClass]
[RegionalLiveTests(nameof(Ticks))]
public class CetusMarketDataTests : LiveMarketDataTestBase
{
	/// <summary>Both sides must request the configured pool and reject a different one.</summary>
	/// <param name="exactInput">Whether the input amount is fixed.</param>
	/// <param name="wrongPool">Whether the router ignores the requested pool.</param>
	[TestMethod]
	[CLSCompliant(false)]
	[DataRow(true, false)]
	[DataRow(false, false)]
	[DataRow(true, true)]
	[DataRow(false, true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task QuoteIsBoundToConfiguredPool(bool exactInput, bool wrongPool)
	{
		var market = new CetusMarket
		{
			PoolId = "0x" + new string('a', 64),
			CoinA = new() { CoinType = CetusExtensions.UsdcCoinType },
			CoinB = new() { CoinType = CetusExtensions.SuiCoinType },
		};
		var pool = wrongPool ? "0x" + new string('b', 64) : market.PoolId;
		var from = exactInput ? market.CoinB.CoinType : market.CoinA.CoinType;
		var target = exactInput ? market.CoinA.CoinType : market.CoinB.CoinType;
		using var http = new HttpClient(new HistoryHttpHandler(request =>
		{
			var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
			AreEqual(market.PoolId, query["include_pools"]);
			AreEqual(exactInput ? "true" : "false", query["by_amount_in"]);
			return new(HttpStatusCode.OK)
			{
				Content = new StringContent($$$"""
					{"code":200,"data":{"request_id":"quote","amount_in":100,"amount_out":90,
					 "paths":[{"id":"{{{pool}}}","provider":"CETUS","from":"{{{from}}}","target":"{{{target}}}",
					 "direction":{{{(exactInput ? "false" : "true")}}},"fee_rate":"0.001","amount_in":100,"amount_out":90}]}}
					"""),
			};
		}))
		{
			BaseAddress = new("https://router.example.test/"),
		};
		using var client = new CetusApiClient(http.BaseAddress.AbsoluteUri);
		HistoryHttpHandler.ReplaceClient(client, http, "_httpClient");

		var quote = exactInput
			? client.GetExactInputQuoteAsync(market, from, target, 100, CancellationToken)
			: client.GetExactOutputQuoteAsync(market, from, target, 90, CancellationToken);
		if (wrongPool)
		{
			var error = await ThrowsAsync<InvalidDataException>(() => quote.AsTask());
			IsTrue(error.Message.Contains(pool, StringComparison.Ordinal));
		}
		else
			AreEqual(market.PoolId, (await quote).PoolId);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CetusMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "SUI-USDC",
		BoardCode = BoardCodes.Cetus,
	};

	/// <inheritdoc />
	/// <remarks>
	/// Ticks are single swaps of one concentrated liquidity pool taken off the Sui
	/// checkpoint stream, and the configured SUI-USDC pool executes roughly one swap a
	/// minute, so the default wait is far too short for it.
	/// </remarks>
	protected override TimeSpan DataTimeout => TimeSpan.FromSeconds(90);
}
