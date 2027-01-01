namespace StockSharp.OSL.Native;

// Placement and cancellation use type/origQty. Queries return orderType/quantity.
sealed record SpotOrder(long Id, long OrderId, string ClientOrderId, string Symbol, string Side,
	string Type, string OrderType, string TimeInForce, decimal? Price, decimal? AvgPrice,
	decimal? OrigQty, decimal? Quantity, decimal ExecutedQty, string Status, string RejectReason, long UpdateTime);
