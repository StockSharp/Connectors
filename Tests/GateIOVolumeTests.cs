namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;

using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Futures = StockSharp.GateIO.Native.Futures;
using GateExtensions = StockSharp.GateIO.Native.Extensions;

[TestClass]
[CLSCompliant(false)]
public class GateIOVolumeTests : BaseTestClass
{
	private static JObject Parameters(object payload)
		=> (JObject)JObject.Parse(JsonConvert.SerializeObject(payload, GateExtensions.CreateJsonSettings()))["req_param"];

	[TestMethod]
	public void FuturesRestRequestsEnableDecimalSizes()
	{
		var request = Futures.HttpClient.CreateRequest(RestSharp.Method.Get);
		IsTrue(request.Parameters.Any(p => p.Name == "X-Gate-Size-Decimal" && (string)p.Value == "1"));
	}

	[TestMethod]
	public void FuturesOrdersPreserveSignedFractionalContractSizes()
	{
		var sell = Parameters(Futures.SocketClient.CreateOrderPlace("t-1", "BTC_USDT", -1.75m, 100m, "gtc", 0.125m, null));
		AreEqual(JTokenType.String, sell["size"].Type);
		AreEqual("-1.75", (string)sell["size"]);
		AreEqual("0.125", (string)sell["iceberg"]);
		AreEqual("gtc", (string)sell["tif"]);

		var buy = Parameters(Futures.SocketClient.CreateOrderPlace("t-2", "BTC_USDT", 0.01m, 0m, "ioc", null, true));
		AreEqual("0.01", (string)buy["size"]);
		IsNull(buy["iceberg"]);
		AreEqual("ioc", (string)buy["tif"]);
	}

	[TestMethod]
	public void FuturesAmendUsesSizeAndPreservesSide()
	{
		var change = Parameters(Futures.SocketClient.CreateOrderAmend("t-3", "BTC_USDT", 42, -0.75m, 100m));
		AreEqual("-0.75", (string)change["size"]);
		IsNull(change["amount"]);
		AreEqual("42", (string)change["order_id"]);
	}

	[TestMethod]
	public void FuturesReceiveDecimalStringsAndLegacyIntegerSizes()
	{
		var order = JsonConvert.DeserializeObject<Futures.Model.Order>("""{"size":"-1.0000000000000001","left":"0.75","iceberg":"0.05"}""");
		AreEqual(-1.0000000000000001m, order.Size.Value);
		AreEqual(0.75m, order.Left.Value);
		AreEqual(0.05m, order.Iceberg.Value);
		var trade = JsonConvert.DeserializeObject<Futures.Model.Trade>("""{"size":12}""");
		AreEqual(12m, trade.Size.Value);
		var entry = JsonConvert.DeserializeObject<Futures.Model.OrderBookEntry>("""{"p":"100","s":"0.1234567890123456"}""");
		AreEqual(0.1234567890123456m, entry.Amount);
	}

	[TestMethod]
	public void DeliveryAndOptionsRejectFractionsInsteadOfChangingTheSize()
	{
		var order = GateExtensions.CreateIntegerOrder("t-4", "contract", -5m, 100m, "gtc", 1m, true);
		AreEqual(-5L, order["size"]);
		AreEqual(1L, order["iceberg"]);
		Throws<ArgumentOutOfRangeException>(() => GateExtensions.CreateIntegerOrder("t-5", "contract", -0.5m, 100m, "gtc", null, false));
		Throws<ArgumentOutOfRangeException>(() => GateExtensions.CreateIntegerOrder("t-6", "contract", 5m, 100m, "gtc", 1.5m, false));
	}
}
