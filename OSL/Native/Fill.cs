namespace StockSharp.OSL.Native;

sealed record Fill(long Id, long TradeId, long OrderId, string Symbol, string Side, decimal Qty,
	decimal Price, string FeeAsset, decimal? TransactFee, [property: JsonProperty("maker")] bool IsMaker, long TransactTime);
