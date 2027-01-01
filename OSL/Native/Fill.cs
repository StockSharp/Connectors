namespace StockSharp.OSL.Native;

sealed record Fill(long Id, long TradeId, long OrderId, string Symbol, string Side, decimal Qty,
	decimal Price, string FeeAsset, decimal? TransactFee, [property: JsonProperty("maker")] bool IsMaker, long TransactTime)
{
	public static Fill FromStream(JToken row)
	{
		var fees = row["feeDetail"] as JArray;
		var currency = (string)fees?.First?["feeCoin"];
		if (fees != null && fees.Any(item => (string)item["feeCoin"] != currency))
			throw new InvalidDataException("OSL HK reported multiple fee currencies for one trade.");

		return new(0, (long)row["tradeId"], (long)row["orderId"], (string)row["symbol"], (string)row["side"],
			(decimal)row["size"], (decimal)row["priceAvg"], currency, fees?.Sum(item => (decimal)item["fee"]),
			(string)row["tradeScope"] == "maker", (long)row["cTime"]);
	}
}
