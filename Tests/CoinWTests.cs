namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.CoinW;
using StockSharp.CoinW.Native;
using StockSharp.Messages;

/// <summary>Anonymous market data checks for CoinW.</summary>
[TestClass]
public class CoinWTests : LiveMarketDataTestBase
{
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task SpotDepthIsAnObjectInsideTheResponseEnvelope()
	{
		await using var server = new HistoryHttpServer(() =>
			"{\"code\":200,\"data\":{\"pair\":\"BTC_USDT\",\"bids\":[[\"100\",\"2\"]],\"asks\":[[\"101\",\"3\"]]}}", CancellationToken);
		using var client = new CoinWRestClient(server.Address.ToString(), server.Address.ToString(), null, null);

		var book = await client.GetSpotOrderBookAsync("BTC_USDT", 20, CancellationToken);

		IsNotNull(book);
		AreEqual("100", book.Bids[0].Price);
		AreEqual("2", book.Bids[0].Volume);
		AreEqual("101", book.Asks[0].Price);
	}

	[TestMethod]
	[Timeout(30000, CooperativeCancellation = true)]
	public async Task SpotTradeHistoryUsesExchangeTimeBeforeFilteringTheUtcRange()
	{
		var reply = """{"code":200,"data":{"BTC_USDT":{"id":78}}}""";
		await using var rest = new HistoryHttpServer(() => reply, CancellationToken);
		using var socket = new WebSocketTestServer();
		var adapter = new CoinWMessageAdapter(new IncrementalIdGenerator())
		{
			Sections = [CoinWSections.Spot],
			SpotRestEndpoint = rest.Address.ToString(),
			SpotPublicWsEndpoint = socket.Endpoint,
		};
		adapter.RemoveTransactionalSupport();
		await using var harness = new MarketDataTestHarness(adapter);
		var timeout = TimeSpan.FromSeconds(5);
		var connect = harness.ConnectAsync(timeout, CancellationToken);
		using var peer = await socket.AcceptAsync(CancellationToken).WaitAsync(timeout, CancellationToken);
		await connect;

		// The same fill has Unix time 1798219525840 on the public WebSocket.
		reply = """
			{"code":200,"data":[{"id":176906347,"type":"SELL","price":"49472.77","amount":"0.002","time":"2026-12-26 01:25:25","pair":"BTC_USDT"}]}
			""";
		var utc = new DateTime(2026, 12, 25, 17, 25, 25, DateTimeKind.Utc);
		var result = await harness.SubscribeAsync<ExecutionMessage>(DataType.Ticks, TestSecurityId,
			m =>
			{
				m.From = utc;
				m.To = utc.AddSeconds(1);
			}, null, timeout, CancellationToken);

		IsNull(result.Error);
		IsNotNull(result.Data);
		AreEqual("176906347", result.Data.TradeStringId);
		AreEqual(utc, result.Data.ServerTime);
		AreEqual(DateTimeKind.Utc, result.Data.ServerTime.Kind);
	}

	[TestMethod]
	[DataRow("1798219525")]
	[DataRow("1798219525000")]
	[DataRow("2026-12-25T17:25:25Z")]
	[DataRow("2026-12-26T01:25:25+08:00")]
	public void SpotTradeTimePreservesAbsoluteTimestamps(string value)
	{
		var time = value.ToCoinWUtcTime();

		AreEqual(new DateTime(2026, 12, 25, 17, 25, 25, DateTimeKind.Utc), time);
		AreEqual(DateTimeKind.Utc, time.Kind);
	}

	[TestMethod]
	public void InvalidTradeTimeCannotBecomeANewTick()
		=> Throws<FormatException>(() => "invalid".ToCoinWUtcTime());

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new CoinWMessageAdapter(new IncrementalIdGenerator())
		{
			Sections = [CoinWSections.Spot],
		};

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC_USDT",
		BoardCode = BoardCodes.CoinW,
	};
}
