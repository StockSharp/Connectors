namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.THORChain;

/// <summary>
/// THORChain publishes market data without credentials.
/// </summary>
[TestClass]
public class THORChainMarketDataTests : LiveMarketDataTestBase
{
	private string _asset = "BTC";

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new THORChainMessageAdapter(new IncrementalIdGenerator())
	{
		Markets = $"{_asset}.{_asset}",
		ProbeVolume = 25m,
	};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = $"RUNE-{_asset}",
		BoardCode = BoardCodes.THORChain,
	};

	/// <inheritdoc />
	[TestMethod]
	[TestCategory("Integration")]
	[Retry(1, MillisecondsDelayBetweenRetries = 1000)]
	[Timeout(120000, CooperativeCancellation = true)]
	public override async Task Level1()
	{
		foreach (var asset in new[] { "BTC", "LTC", "BCH" })
		{
			_asset = asset;
			try
			{
				await base.Level1();
				return;
			}
			catch (InvalidOperationException error) when (error.Message.StartsWith("THORChain HTTP 400 ", StringComparison.Ordinal) &&
				error.Message.Contains("trading is halted", StringComparison.OrdinalIgnoreCase))
			{
				TestContext.WriteLine($"THORChain halted swaps for {TestSecurityId.SecurityCode}.");
			}
		}

		Inconclusive("THORChain halted swap quotes for BTC, LTC, and BCH.");
	}

	/// <inheritdoc />
	/// <remarks>
	/// Both are rebuilt from Midgard swap actions that carry RUNE on one leg, and
	/// nowadays traffic is almost entirely asset to asset - RUNE shows up only as the
	/// internal or affiliate leg, which the adapter ignores. The history window often
	/// has no direct RUNE swaps. Level1 exercises executable quotes for an active pool.
	/// </remarks>
	protected override DataType[] SkippedDataTypes =>
	[
		DataType.Ticks,
		.. THORChainMessageAdapter.AllTimeFrames.Select(tf => tf.TimeFrame()),
	];
}
