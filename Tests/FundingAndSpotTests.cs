namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class FundingAndSpotTests : HistoryTestBase
{
	private static Kucoin.Native.Authenticator CreateAuth() => new("key".Secure(), "secret".Secure(), "pass".Secure());

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task KucoinSpotOrderLifecycle()
	{
		var response = """{"code":"200000","data":{"orderId":"new"}}""";
		await using var server = new HistoryHttpServer(() => response, CancellationToken);
		using var auth = CreateAuth();
		using var client = new Kucoin.Native.Spot.HttpClient(false, server.Address.GetLeftPart(UriPartial.Authority), auth);
		AreEqual("new", await client.RegisterOrder("42", "buy", "BTC-USDT", "limit", null, 1, 2, null, null, null, null, null, CancellationToken));
		AreEqual("/api/v1/hf/orders", server.RequestTarget);
		AreEqual("42", (string)JObject.Parse(server.RequestBody)["clientOid"]);
		var step = 0;
		await using var open = new HistoryHttpServer(() => ++step == 1
			? """{"code":"200000","data":{"symbols":["BTC-USDT"]}}"""
			: """{"code":"200000","data":[{"symbol":"BTC-USDT","id":"new","clientOid":"42","active":true}]}""", CancellationToken);
		using var lookup = new Kucoin.Native.Spot.HttpClient(false, open.Address.GetLeftPart(UriPartial.Authority), auth);
		var order = (await lookup.GetOrders(false, CancellationToken)).Single();
		AreEqual("/api/v1/hf/orders/active?symbol=BTC-USDT", open.RequestTarget);
		AreEqual("42", order.ClientOid);
		AreEqual(true, order.IsActive);
		await client.CancelOrder("42", "BTC-USDT", false, CancellationToken);
		AreEqual("/api/v1/hf/orders/client-order/42?symbol=BTC-USDT", server.RequestTarget);
		await client.CancelAllOrders("BTC-USDT", CancellationToken);
		AreEqual("/api/v1/hf/orders?symbol=BTC-USDT", server.RequestTarget);
		await client.CancelAllOrders(null, CancellationToken);
		AreEqual("/api/v1/hf/orders/cancelAll", server.RequestTarget);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task KucoinWithdrawalUsesAddressAndMemo()
	{
		await using var server = new HistoryHttpServer(() => """{"code":"200000","data":{"withdrawalId":"test"}}""", CancellationToken);
		using var auth = CreateAuth();
		using var client = new Kucoin.Native.Spot.HttpClient(false, server.Address.GetLeftPart(UriPartial.Authority), auth);
		AreEqual("test", await client.Withdraw("XRP", 5m, new() { Type = WithdrawTypes.Crypto, CryptoAddress = "recipient", PaymentId = "memo" }, CancellationToken));
		AreEqual("/api/v3/withdrawals", server.RequestTarget);
		var body = JObject.Parse(server.RequestBody);
		AreEqual("ADDRESS", (string)body["withdrawType"]);
		AreEqual("recipient", (string)body["toAddress"]);
		AreEqual("memo", (string)body["memo"]);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task KrakenDoesNotUseAnApiKeyAsRecipient()
	{
		await using var server = new HistoryHttpServer(() => """{"result":{"refid":"invalid"}}""", CancellationToken);
		using var client = new Kraken.Native.Spot.SpotHttpClient("TEST_API_KEY".Secure(), "dGVzdA==".Secure(), server.Address.AbsoluteUri);
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.Withdraw("BTC", 1, new() { Type = WithdrawTypes.Crypto }, CancellationToken));
		AreEqual(0, server.RequestTimes.Count);
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task KrakenFundingSignsTheExactBodyAndUsesTheVerifiedDestination()
	{
		await using var server = new HistoryHttpServer(() => """{"withdrawal_id":"local"}""", CancellationToken);
		using var client = new Kraken.Native.Spot.SpotHttpClient("TEST_API_KEY".Secure(), "dGVzdA==".Secure(), server.Address.AbsoluteUri);
		var method = Guid.NewGuid();
		var result = await client.Withdraw("USDC", 1.25m, new() { Type = WithdrawTypes.Crypto, CryptoAddress = "recipient" },
			CancellationToken, "ABR6SXP-SF6CY-VJMONY", method);
		AreEqual("local", result);
		AreEqual("/funding/v1/withdrawals", server.RequestTarget);
		var body = JObject.Parse(server.RequestBody);
		AreEqual("recipient", (string)body["expected_address"]);
		AreEqual("ABR6SXP-SF6CY-VJMONY", (string)body["address_id"]);
		AreEqual(method.ToString(), (string)body["scope"]["method_id"]);
		AreEqual("1.25", (string)body["amount"]["asset_amount"]["amount"]);
		IsFalse(server.RequestBody.Contains("TEST_API_KEY", StringComparison.Ordinal));
		var digest = System.Security.Cryptography.SHA256.HashData((server.RequestHeaders["API-Nonce"] + server.RequestBody).UTF8());
		var input = server.RequestTarget.UTF8().Concat(digest).ToArray();
		AreEqual(Convert.ToBase64String(System.Security.Cryptography.HMACSHA512.HashData("test".UTF8(), input)), server.RequestHeaders["API-Sign"]);
	}
}
