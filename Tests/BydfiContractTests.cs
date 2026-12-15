namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using StockSharp.BYDFi.Native;
using StockSharp.BYDFi.Native.Model;

[TestClass]
public class BydfiContractTests : HistoryTestBase
{
	private static BYDFiRestClient CreateClient(Func<Uri, string> reply)
	{
		var client = new BYDFiRestClient("https://example.test/api", null, null);
		var http = new HttpClient(new HistoryHttpHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(reply(req.RequestUri), Encoding.UTF8, "application/json"),
		}));
		HistoryHttpHandler.ReplaceClient(client, http, "_http");
		return client;
	}

	[TestMethod]
	public async Task TradeCarriesSymbolAndTimestamp()
	{
		using var client = CreateClient(uri =>
		{
			AreEqual("/api/v1/contract/deals/BTC_USDT", uri.AbsolutePath);
			return """{"success":true,"code":0,"data":[{"p":46721.5,"v":3,"T":1,"t":1797268035474,"i":"274333912"}]}""";
		});
		var trade = (await client.GetPublicTradesAsync("BTC-USDT", 5, CancellationToken))[0];
		AreEqual("BTC-USDT", trade.Symbol);
		AreEqual(1797268035474L, trade.Time);
		AreEqual("274333912", trade.Id);
	}

	[TestMethod]
	public async Task KlinesUseSecondsAndParallelColumns()
	{
		using var client = CreateClient(uri =>
		{
			AreEqual("/api/v1/contract/kline/BTC_USDT", uri.AbsolutePath);
			IsTrue(uri.Query.Contains("interval=Min1", StringComparison.Ordinal));
			IsTrue(uri.Query.Contains("start=1797256800&", StringComparison.Ordinal));
			return """{"success":true,"code":0,"data":{"time":[1797256800,1797256860],"open":[10,20],"close":[11,21],"high":[13,23],"low":[9,19],"vol":[7,8]}}""";
		});
		var from = DateTimeOffset.FromUnixTimeSeconds(1797256800).UtcDateTime;
		var bars = await client.GetCandlesAsync("BTC-USDT", TimeSpan.FromMinutes(1), from, from.AddMinutes(1), 2, CancellationToken);
		AreEqual(2, bars.Length);
		AreEqual("BTC-USDT", bars[0].Symbol);
		AreEqual("1797256800000", bars[0].OpenTime);
		AreEqual("21", bars[1].Close);
	}

	[TestMethod]
	public async Task OrderBookUsesArrayLevels()
	{
		using var client = CreateClient(uri =>
		{
			AreEqual("/api/v1/contract/depth/BTC_USDT", uri.AbsolutePath);
			return """{"success":true,"code":0,"data":{"asks":[[11,10,1]],"bids":[[10,12,2]],"timestamp":1797268035596}}""";
		});
		var book = await client.GetOrderBookAsync("BTC-USDT", 5, CancellationToken);
		AreEqual(1797268035596L, book.EventTime);
	}

	private static BYDFiRestClient CreatePrivateClient(Func<string, string, string> reply)
	{
		var client = new BYDFiRestClient("https://example.test/api", "test-key".Secure(), "test-secret".Secure());
		var http = new HttpClient(new HistoryHttpHandler(req =>
		{
			AreEqual("test-key", req.Headers.GetValues("ApiKey").Single());
			var timestamp = req.Headers.GetValues("Request-Time").Single();
			var parameters = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? req.RequestUri.Query.TrimStart('?');
			var signature = HMACSHA256.HashData("test-secret"u8, Encoding.UTF8.GetBytes("test-key" + timestamp + parameters));
			AreEqual(Convert.ToHexString(signature).ToLowerInvariant(), req.Headers.GetValues("Signature").Single());

			var data = reply(req.Method + " " + req.RequestUri.PathAndQuery, parameters);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("{\"code\":0,\"success\":true,\"data\":" + data + "}", Encoding.UTF8, "application/json"),
			};
		}));
		HistoryHttpHandler.ReplaceClient(client, http, "_http");
		return client;
	}

	[TestMethod]
	public async Task PrivateSnapshotsUseContractFieldsAndSignedSortedQuery()
	{
		using var client = CreatePrivateClient((path, _) => path switch
		{
			"GET /api/v1/private/account/assets" => """[{"currency":"USDT","cashBalance":20.5,"availableBalance":18,"frozenBalance":2.5}]""",
			"GET /api/v1/private/position/open_positions?symbol=BTC_USDT" => """[{"symbol":"BTC_USDT","positionType":2,"holdVol":3,"openType":1,"holdAvgPrice":123,"unRealizedPnl":4}]""",
			"GET /api/v1/private/order/list/history_orders?end_time=2000&page_num=1&page_size=100&start_time=1000&states=1%2C2%2C3%2C4%2C5&symbol=BTC_USDT" =>
				"""[{"symbol":"BTC_USDT","orderId":"91","externalOid":"test","vol":3,"side":4,"dealVol":1,"orderType":2,"state":2}]""",
			"GET /api/v1/private/order/list/order_deals/v3?end_time=2000&page_num=1&page_size=1000&start_time=1000&symbol=BTC_USDT" =>
				"""[{"id":"234","orderId":"91","symbol":"BTC_USDT","vol":1,"price":120.5,"side":2,"timestamp":1500}]""",
			_ => throw new InvalidOperationException(path),
		});
		var balance = (await client.GetBalancesAsync("W001", CancellationToken)).Single();
		AreEqual("USDT", balance.Asset);
		AreEqual("20.5", balance.Balance);
		var position = (await client.GetPositionsAsync("W001", "BTC-USDT", CancellationToken)).Single();
		AreEqual("SELL", position.Side);
		AreEqual("3", position.Quantity);
		AreEqual("4", position.UnrealizedPnl);
		var from = DateTime.UnixEpoch.AddSeconds(1);
		var to = from.AddSeconds(1);
		var order = (await client.GetHistoryOrdersAsync("W001", "BTC-USDT", from, to, 1000, CancellationToken)).Single();
		AreEqual("91", order.OrderId);
		AreEqual("BTC-USDT", order.Symbol);
		AreEqual("SELL", order.Side);
		AreEqual("PARTIALLY_FILLED", order.Status);
		AreEqual("POST_ONLY", order.TimeInForce);
		IsTrue(order.IsReduceOnly);
		var trade = (await client.GetUserTradesAsync("W001", "BTC-USDT", from, to, 1000, CancellationToken)).Single();
		AreEqual("234", trade.Id);
		AreEqual("BUY", trade.Side);
		AreEqual("1", trade.Quantity);
		AreEqual(1500L, trade.Time);
	}

	[TestMethod]
	public async Task CreateAndEditUseNumericOrderParameters()
	{
		using var client = CreatePrivateClient((path, body) =>
		{
			if (path == "GET /api/v1/private/position/position_mode")
				return "2";
			if (path == "GET /api/v1/private/order/get/91")
				return """{"symbol":"BTC_USDT","orderId":"91","externalOid":"client-1","side":1,"state":2,"orderType":2,"vol":2}""";

			var json = JObject.Parse(body);
			AreEqual(2m, (decimal)json["vol"]);
			AreEqual(100m, (decimal)json["price"]);
			IsNull(json["wallet"]);
			if (path == "POST /api/v1/private/order/create")
			{
				AreEqual(1, (int)json["side"]);
				AreEqual(2, (int)json["type"]);
				AreEqual(1, (int)json["openType"]);
				AreEqual(3, (int)json["leverage"]);
				AreEqual(2, (int)json["positionMode"]);
				AreEqual("BTC_USDT", (string)json["symbol"]);
				AreEqual("client-1", (string)json["externalOid"]);
				return """{"orderId":"91","ts":123456789}""";
			}

			AreEqual("POST /api/v1/private/order/change_limit_order", path);
			AreEqual(91L, (long)json["orderId"]);
			return "92";
		});

		var placed = await client.PlaceOrderAsync(new()
		{
			Wallet = "W001", Symbol = "BTC-USDT", Price = 100, Quantity = 2,
			Type = BYDFiOrderTypes.Limit, Side = BYDFiSides.Buy, TimeInForce = BYDFiTimeInForce.PostOnly,
			Leverage = 3, OpenType = 1, ClientOrderId = "client-1",
		}, CancellationToken);

		AreEqual("91", placed.OrderId);
		AreEqual("BTC-USDT", placed.Symbol);
		AreEqual(123456789L, placed.CreateTime);
		var edited = await client.EditOrderAsync(new()
		{
			Wallet = "W001", Symbol = "BTC-USDT", Price = 100, Quantity = 2, OrderId = 91, Side = BYDFiSides.Buy,
		}, CancellationToken);
		AreEqual("92", edited.OrderId);
		AreEqual("client-1", edited.ClientOrderId);
		AreEqual("POST_ONLY", edited.TimeInForce);
	}

	[TestMethod]
	public async Task CancellationDoesNotAcceptPerOrderFailure()
	{
		using var client = CreatePrivateClient((path, body) =>
		{
			if (path == "GET /api/v1/private/order/get/91")
				return """{"orderId":"91","vol":3,"symbol":"BTC_USDT","side":3,"state":2,"orderType":1}""";

			AreEqual("POST /api/v1/private/order/cancel", path);
			AreEqual("[91]", body);
			return """[{"orderId":91,"errorCode":2041,"errorMsg":"rejected"}]""";
		});

		var error = await Assert.ThrowsExactlyAsync<BYDFiApiException>(async () =>
			await client.CancelOrderAsync(new() { Wallet = "W001", Symbol = "BTC-USDT", OrderId = 91 }, CancellationToken));
		AreEqual(2041, error.Code);
	}

	[TestMethod]
	public async Task PrivateRequestsRejectLegacySubWalletBeforeSending()
	{
		using var client = CreatePrivateClient((path, _) => throw new InvalidOperationException(path));
		await Assert.ThrowsExactlyAsync<NotSupportedException>(async () => await client.GetBalancesAsync("W002", CancellationToken));
	}

	[TestMethod]
	public async Task OpenOrdersFilterAfterPagination()
	{
		using var client = CreatePrivateClient((path, _) => path switch
		{
			"GET /api/v1/private/order/list/open_orders?page_num=1&page_size=100" =>
				new JArray(Enumerable.Range(1, 100).Select(id => new JObject { ["orderId"] = id, ["symbol"] = "ETH_USDT" })).ToString(),
			"GET /api/v1/private/order/list/open_orders?page_num=2&page_size=100" =>
				"""[{"orderId":"101","symbol":"BTC_USDT","vol":1,"state":2,"side":4}]""",
			_ => throw new InvalidOperationException(path),
		});
		var open = await client.GetOpenOrdersAsync("W001", "BTC-USDT", null, null, CancellationToken);
		AreEqual("101", open.Single().OrderId);
		IsTrue(open.Single().IsReduceOnly);
	}

	[TestMethod]
	public async Task TriggerOrdersUseDedicatedRoutesAndNeverCancelOtherOrders()
	{
		using var client = CreatePrivateClient((path, body) =>
		{
			if (path == "GET /api/v1/private/position/position_mode")
				return "1";
			if (path.StartsWith("GET /api/v1/private/planorder/list/orders?", StringComparison.Ordinal))
				return """[{"id":"301","side":4,"state":1,"symbol":"BTC_USDT","orderType":5}]""";
			if (path.StartsWith("GET /api/v1/private/trackorder/list/orders?", StringComparison.Ordinal))
				return """[{"id":"302","orderId":0,"side":4,"state":0,"symbol":"BTC_USDT"},{"id":"303","side":4,"state":2,"symbol":"BTC_USDT"}]""";

			if (path == "POST /api/v1/private/planorder/cancel")
			{
				var item = JArray.Parse(body).Single();
				AreEqual(301L, (long)item["orderId"]);
				AreEqual("BTC_USDT", (string)item["symbol"]);
				return "null";
			}

			var json = JObject.Parse(body);
			AreEqual("BTC_USDT", (string)json["symbol"]);
			if (path == "POST /api/v1/private/trackorder/cancel")
			{
				AreEqual(302L, (long)json["trackOrderId"]);
				return "null";
			}

			AreEqual(4, (int)json["side"]);
			AreEqual(1, (int)json["positionMode"]);
			IsNull(json["reduceOnly"]);
			if (path == "POST /api/v1/private/planorder/place/v2")
			{
				AreEqual(2, (int)json["triggerType"]);
				AreEqual(5, (int)json["orderType"]);
				AreEqual(120m, (decimal)json["triggerPrice"]);
				return "301";
			}

			AreEqual("POST /api/v1/private/trackorder/place", path);
			AreEqual(0.02m, (decimal)json["backValue"]);
			return "302";
		});

		foreach (var type in new[] { BYDFiOrderTypes.StopMarket, BYDFiOrderTypes.TrailingStopMarket })
		{
			var order = await client.PlaceOrderAsync(new()
			{
				Wallet = "W001", Symbol = "BTC-USDT", Side = BYDFiSides.Sell, PositionSide = BYDFiPositionSides.Long,
				Type = type, IsReduceOnly = true, Quantity = 2, StopPrice = 120, CallbackRate = 2,
			}, CancellationToken);
			AreEqual(type == BYDFiOrderTypes.StopMarket ? "301" : "302", order.OrderId);
		}

		var active = await client.GetTriggersAsync("W001", "BTC-USDT", null, null, true, 100, CancellationToken);
		AreEqual(2, active.Length);
		foreach (var order in active)
		{
			var result = await client.CancelOrderAsync(new()
			{
				Wallet = "W001", Existing = order, Symbol = "BTC-USDT", OrderId = order.OrderId.ToLong(),
			}, CancellationToken);
			AreEqual("CANCELED", result.Status);
		}
	}
}
