namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

using StockSharp.BitStamp;
using StockSharp.BitStamp.Native;
using StockSharp.BitStamp.Native.Model;
using StockSharp.Messages;

/// <summary>
/// Bitstamp publishes market data without credentials.
/// </summary>
[TestClass]
public class BitStampMarketDataTests : LiveMarketDataTestBase
{
	[TestMethod]
	public void TickerPreservesDecimalsTimeAndMarket()
	{
		var ticker = JsonConvert.DeserializeObject<Ticker>("""
			{"timestamp":"1797285436","market":"USDC/USD","last":"0.99997","bid":"0.99996","ask":"0.99998","volume":"1581.00528194"}
			""");
		var level1 = ticker.ToLevel1(ticker.Market.ToStockSharp(), 23);
		AreEqual("USDC/USD", level1.SecurityId.SecurityCode);
		AreEqual(23L, level1.OriginalTransactionId);
		AreEqual(DateTime.UnixEpoch.AddSeconds(1797285436), level1.ServerTime);
		AreEqual(0.99997m, level1.Changes[Level1Fields.LastTradePrice]);
		AreEqual(0.99996m, level1.Changes[Level1Fields.BestBidPrice]);
		AreEqual(0.99998m, level1.Changes[Level1Fields.BestAskPrice]);
		AreEqual(1581.00528194m, level1.Changes[Level1Fields.Volume]);
		IsFalse(level1.Changes.ContainsKey(Level1Fields.LowPrice));
	}

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(120000, CooperativeCancellation = true)]
	public Task Level1UpdatesAfterInitialSnapshot() => RunAsync(async harness =>
	{
		async Task Check(SecurityId id)
		{
			DateTime? first = null;
			var ticker = await harness.SubscribeAsync<Level1ChangeMessage>(DataType.Level1, id, null, m =>
			{
				first ??= m.ServerTime;
				return m.ServerTime > first && m.Changes.ContainsKey(Level1Fields.LastTradePrice);
			}, DataTimeout, CancellationToken);
			CheckData(ticker, "subsequent ticker updates");
			AreEqual(id, ticker.Data.SecurityId);
			AreEqual(ticker.TransactionId, ticker.Data.OriginalTransactionId);
		}

		await Task.WhenAll(Check(TestSecurityId), Check(new() { SecurityCode = "ETH/USD", BoardCode = BoardCodes.BitStamp }));
	});

	[TestMethod]
	[TestCategory("Integration")]
	[Timeout(90000, CooperativeCancellation = true)]
	public Task LongBaseAssetBookKeepsItsSecurityId() => RunAsync(async harness =>
	{
		var id = new SecurityId { SecurityCode = "USDC/USD", BoardCode = BoardCodes.BitStamp };
		var book = await harness.SubscribeAsync<QuoteChangeMessage>(DataType.MarketDepth, id, null,
			m => m.Bids.Length + m.Asks.Length > 0, TimeSpan.FromSeconds(15), CancellationToken);
		CheckData(book, "USDC/USD order book");
		AreEqual(id, book.Data.SecurityId);
	});

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CancelAllUsesV2ResponseAndSignsAnEmptyRequest()
	{
		await using var server = new HistoryHttpServer(() => """{"canceled":[],"success":true}""", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		await client.CancelAllOrders(null, CancellationToken);
		AreEqual("/v2/cancel_all_orders/", server.RequestTarget);
		VerifySignature(server);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task SignTheExactTransactionsForm()
	{
		await using var server = new HistoryHttpServer(() => "[]", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		await client.RequestUserTransactions(null, 200, 100, CancellationToken);
		AreEqual("/v2/user_transactions/", server.RequestTarget);
		AreEqual("offset=200&limit=100", server.RequestBody);
		AreEqual("application/x-www-form-urlencoded", server.RequestHeaders["Content-Type"]);
		VerifySignature(server);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task MissingBankTransferTypeMustNotSendTheAmountAsType()
	{
		await using var server = new HistoryHttpServer(() => """{"id":123}""", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		var wire = new WithdrawInfo { Type = WithdrawTypes.BankWire, BankDetails = new() { Currency = CurrencyTypes.EUR } };
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await client.Withdraw("EUR", 10m, wire, null, CancellationToken));
		AreEqual(0, server.RequestTimes.Count);
	}

	[TestMethod]
	[DataRow(BitStampWireTypes.Sepa, "sepa")]
	[DataRow(BitStampWireTypes.International, "international")]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task BankTransferFormSignsTheSelectedType(BitStampWireTypes type, string expected)
	{
		await using var server = new HistoryHttpServer(() => """{"id":123}""", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		var wire = new WithdrawInfo
		{
			Type = WithdrawTypes.BankWire,
			BankDetails = new() { Currency = CurrencyTypes.EUR, AccountName = "Test & Co", Name = "Test", Iban = "test-iban", Bic = "test-bic" },
			Comment = "Тест",
		};
		AreEqual(123L, await client.Withdraw("EUR", 10.25m, wire, type, CancellationToken));
		var body = server.RequestBody;
		IsTrue(body.Contains($"type={expected}", StringComparison.Ordinal));
		IsTrue(body.Contains("amount=10.25", StringComparison.Ordinal));
		IsTrue(body.Contains("iban=test-iban", StringComparison.Ordinal));
		IsTrue(body.Contains("bic=test-bic", StringComparison.Ordinal));
		IsTrue(body.Contains("name=Test%20%26%20Co", StringComparison.Ordinal));
		AreEqual(type == BitStampWireTypes.International, body.Contains("bank_name=", StringComparison.Ordinal));
		VerifySignature(server);
	}

	private static void VerifySignature(HistoryHttpServer server)
	{
		var headers = server.RequestHeaders;
		AreEqual("BITSTAMP test-key", headers["X-Auth"]);
		AreEqual("v2", headers["X-Auth-Version"]);
		var contentType = server.RequestBody.Length == 0 ? "" : headers["Content-Type"];
		var signed = headers["X-Auth"] + "POST" + server.Address.Host + server.RequestTarget + contentType
			+ headers["X-Auth-Nonce"] + headers["X-Auth-Timestamp"] + "v2" + server.RequestBody;
		var expected = HMACSHA256.HashData("test-secret"u8, Encoding.UTF8.GetBytes(signed));
		AreEqual(Convert.ToHexString(expected), headers["X-Auth-Signature"].ToUpperInvariant());
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CancelByMarketCannotFallBackToGlobal()
	{
		await using var server = new HistoryHttpServer(() => """{"canceled":[],"success":true}""", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		await client.CancelAllOrders("usdcusd", CancellationToken);
		AreEqual("/v2/cancel_all_orders/usdcusd/", server.RequestTarget);
		VerifySignature(server);
		foreach (var invalid in new[] { "", " ", "..", "btc/..", "btc?query" })
			await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await client.CancelAllOrders(invalid, CancellationToken));
		AreEqual(1, server.RequestTimes.Count);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task CancelFailureIsNotReportedAsSuccess()
	{
		await using var server = new HistoryHttpServer(() => """{"success":false}""", CancellationToken);
		using var client = new BitStamp.Native.HttpClient(server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await client.CancelAllOrders(null, CancellationToken));
	}

	[TestMethod]
	[DataRow("usdc", "usd", "USDC/USD")]
	[DataRow("bch", "eur", "BCH/EUR")]
	[DataRow("btc", "usd", "BTC/USD")]
	public void TradeUsesTheActualCurrencyPair(string asset, string quote, string expected)
	{
		var trade = JsonConvert.DeserializeObject<UserTransaction>($$"""
			{"order_id":111,"type":"2","datetime":"2022-03-01 10:54:53.849000","self_trade":true,"self_trade_order_id":1,
			 "{{asset}}":"-0.12345678","{{quote}}":"3.7","{{asset}}_{{quote}}":"30.02"}
			""");
		var (security, price, volume) = trade.GetTrade();
		AreEqual(expected, security.SecurityCode);
		AreEqual(30.02m, price);
		AreEqual(0.12345678m, volume);
		AreEqual(849, trade.Time.Millisecond);
	}

	[TestMethod]
	public void MarketMetadataDistinguishesValueAndQuantity()
	{
		var symbol = JsonConvert.DeserializeObject<Symbol>("""
			{"name":"BTC/USD","url_symbol":"btcusd","base_decimals":8,"counter_decimals":2,"minimum_order":"10.00 USD"}
			""");
		var security = symbol.ToSecurityMessage(89);
		AreEqual(2, security.Decimals);
		AreEqual(0.01m, security.PriceStep);
		AreEqual(0.00000001m, security.VolumeStep);
		IsNull(security.MinVolume);
		AreEqual(89L, security.OriginalTransactionId);
	}

	[TestMethod]
	public async Task HistoryIncludesFirstOpenAndSkipsOverlap()
	{
		var start = new DateTime(2026, 12, 14, 14, 0, 0, DateTimeKind.Utc);
		var frame = TimeSpan.FromMinutes(1);
		Ohlc At(int i) => new() { Time = start + i * frame };

		var requests = new List<DateTime>();
		ValueTask<IEnumerable<Ohlc>> Load(DateTime from)
		{
			requests.Add(from);
			return new(requests.Count switch
			{
				1 => [At(1), At(-1), At(0)],
				2 => [At(1), At(2), At(3)],
				_ => throw new InvalidOperationException(),
			});
		}

		var opens = new List<DateTime>();
		await foreach (var candle in BitStampMessageAdapter.ReadHistoryAsync(start, At(2).Time, frame, 10, TimeSpan.Zero, Load, CancellationToken))
			opens.Add(candle.Time);

		AreEqual(2, requests.Count);
		AreEqual(At(2).Time, requests[1]);
		AreEqual(3, opens.Count);
		for (var i = 0; i < opens.Count; i++)
			AreEqual(At(i).Time, opens[i]);
	}

	[TestMethod]
	[DataRow(20000, CandleStates.Active)]
	[DataRow(59999, CandleStates.Active)]
	[DataRow(60000, CandleStates.Finished)]
	[DataRow(120000, CandleStates.Finished)]
	public void RestCandlesKeepTheirFormingState(int elapsedMilliseconds, CandleStates expected)
	{
		var open = new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc);
		var candle = JsonConvert.DeserializeObject<Ohlc>(JsonConvert.SerializeObject(new
		{
			timestamp = (long)open.ToUnix(), open = "100", high = "110", low = "90", close = "105", volume = "12.5",
		}));
		var subscription = new MarketDataMessage { TransactionId = 42, DataType2 = TimeSpan.FromMinutes(1).TimeFrame() };

		var message = candle.ToCandleMessage(subscription, open.AddMilliseconds(elapsedMilliseconds));

		AreEqual(expected, message.State);
		AreEqual(open, message.OpenTime);
		AreEqual(105m, message.ClosePrice);
		AreEqual(12.5m, message.TotalVolume);
	}

	/// <inheritdoc />
	protected override MessageAdapter CreateAdapter() => new BitStampMessageAdapter(new IncrementalIdGenerator());

	/// <inheritdoc />
	protected override SecurityId TestSecurityId => new()
	{
		SecurityCode = "BTC/USD",
		BoardCode = BoardCodes.BitStamp,
	};
}
