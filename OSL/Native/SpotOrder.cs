namespace StockSharp.OSL.Native;

// Placement and cancellation use type/origQty. Queries return orderType/quantity.
sealed record SpotOrder(long Id, long OrderId, string ClientOrderId, string Symbol, string Side,
	string Type, string OrderType, string TimeInForce, decimal? Price, decimal? AvgPrice,
	decimal? OrigQty, decimal? Quantity, decimal ExecutedQty, string Status, string RejectReason, long UpdateTime)
{
	public static SpotOrder FromStream(JToken row)
	{
		var type = ((string)row["orderType"]).ToUpperInvariant();
		var side = ((string)row["side"]).ToUpperInvariant();
		var status = ((string)row["status"]).ToUpperInvariant();
		var executed = (decimal)row["accBaseVolume"];
		// A market buy reports newSize in quote currency. Only executed base units
		// can be used to calculate the remaining base quantity.
		var quantity = type == "MARKET" && side == "BUY"
			? status == "FILLED" ? executed : (decimal?)null
			: (decimal)row["newSize"];

		return new(0, (long)row["orderId"], (string)row["clientOid"], (string)row["instId"], side, null, type,
			((string)row["force"])?.Replace('-', '_').ToUpperInvariant(), (decimal?)row["price"], (decimal?)row["priceAvg"],
			null, quantity, executed, status == "LIVE" ? "NEW" : status, null, (long)row["uTime"]);
	}
}
