namespace StockSharp.BYDFi.Native.Model;

[JsonConverter(typeof(StringEnumConverter))]
enum BYDFiSides
{
	[EnumMember(Value = "BUY")]
	Buy,

	[EnumMember(Value = "SELL")]
	Sell,
}

[JsonConverter(typeof(StringEnumConverter))]
enum BYDFiOrderTypes
{
	[EnumMember(Value = "LIMIT")]
	Limit,

	[EnumMember(Value = "MARKET")]
	Market,

	[EnumMember(Value = "STOP")]
	Stop,

	[EnumMember(Value = "TAKE_PROFIT")]
	TakeProfit,

	[EnumMember(Value = "STOP_MARKET")]
	StopMarket,

	[EnumMember(Value = "TAKE_PROFIT_MARKET")]
	TakeProfitMarket,

	[EnumMember(Value = "TRAILING_STOP_MARKET")]
	TrailingStopMarket,
}

[JsonConverter(typeof(StringEnumConverter))]
enum BYDFiPositionSides
{
	[EnumMember(Value = "BOTH")]
	Both,

	[EnumMember(Value = "LONG")]
	Long,

	[EnumMember(Value = "SHORT")]
	Short,
}

[JsonConverter(typeof(StringEnumConverter))]
enum BYDFiTimeInForce
{
	[EnumMember(Value = "GTC")]
	GoodTillCanceled,

	[EnumMember(Value = "IOC")]
	ImmediateOrCancel,

	[EnumMember(Value = "FOK")]
	FillOrKill,

	[EnumMember(Value = "POST_ONLY")]
	PostOnly,
}

[JsonConverter(typeof(StringEnumConverter))]
enum BYDFiWorkingTypes
{
	[EnumMember(Value = "CONTRACT_PRICE")]
	ContractPrice,

	[EnumMember(Value = "MARK_PRICE")]
	MarkPrice,
}

sealed class BYDFiPlaceOrderRequest
{
	public int Leverage { get; init; } = 1;

	public int OpenType { get; init; } = 1;

	public long? PositionId { get; init; }

	public string Wallet { get; init; }

	public string Symbol { get; init; }

	public BYDFiSides Side { get; init; }

	public BYDFiPositionSides PositionSide { get; init; }

	public BYDFiOrderTypes Type { get; init; }

	public bool? IsReduceOnly { get; init; }

	public bool? IsClosePosition { get; init; }

	public decimal? Quantity { get; init; }

	public decimal? Price { get; init; }

	public string ClientOrderId { get; init; }

	public decimal? StopPrice { get; init; }

	public decimal? ActivationPrice { get; init; }

	public decimal? CallbackRate { get; init; }

	public BYDFiTimeInForce? TimeInForce { get; init; }

	public BYDFiWorkingTypes? WorkingType { get; init; }
}

sealed class BYDFiEditOrderRequest
{
	public string Wallet { get; init; }

	public long? OrderId { get; init; }

	public string ClientOrderId { get; init; }

	public string Symbol { get; init; }

	public BYDFiSides Side { get; init; }

	public decimal Quantity { get; init; }

	public decimal Price { get; init; }
}

sealed class BYDFiCancelOrderRequest
{
	public BYDFiOrder Existing { get; init; }

	public string Wallet { get; init; }

	public long? OrderId { get; init; }

	public string ClientOrderId { get; init; }

	public string Symbol { get; init; }
}

enum BYDFiOrderSource
{
	Regular,
	Plan,
	Trailing,
}

sealed class BYDFiOrder
{
	[JsonProperty("symbol")]
	public string Contract { get; init; }

	[JsonIgnore]
	public string Symbol => Contract?.NormalizeSymbol();

	[JsonProperty("id")]
	public string TriggerId { get; init; }

	[JsonProperty("orderId")]
	public string ExchangeId { get; init; }

	[JsonIgnore]
	public BYDFiOrderSource Source { get; set; }

	[JsonIgnore]
	public string OrderId => Source == BYDFiOrderSource.Regular ? ExchangeId : TriggerId;

	[JsonProperty("externalOid")]
	public string ClientOrderId { get; init; }

	[JsonProperty("price")]
	public string Price { get; init; }

	[JsonProperty("vol")]
	public string Quantity { get; init; }

	[JsonProperty("dealAvgPrice")]
	public string AveragePrice { get; init; }

	[JsonProperty("dealVol")]
	public string FilledQuantity { get; init; }

	[JsonProperty("orderType")]
	public int Type { get; init; }

	[JsonIgnore]
	public string OrderType => Source switch
	{
		BYDFiOrderSource.Trailing => "TRAILING_STOP_MARKET",
		BYDFiOrderSource.Plan => "STOP",
		_ => Type == 5 ? "MARKET" : "LIMIT",
	};

	[JsonIgnore]
	public string TimeInForce => Type switch
	{
		1 => "GTC",
		2 => "POST_ONLY",
		3 => "IOC",
		4 => "FOK",
		_ => null,
	};

	[JsonProperty("side")]
	public int Direction { get; init; }

	[JsonIgnore]
	public string Side => Direction.ToOrderSide();

	[JsonProperty("state")]
	public int State { get; set; }

	[JsonIgnore]
	public string Status => (Source, State) switch
	{
		(BYDFiOrderSource.Regular, 1) => "PENDING",
		(BYDFiOrderSource.Regular, 2) => FilledQuantity.ToDecimal() > 0 ? "PARTIALLY_FILLED" : "NEW",
		(BYDFiOrderSource.Regular, 3) => "FILLED",
		(BYDFiOrderSource.Regular, 4) => "CANCELED",
		(BYDFiOrderSource.Regular, 5) => "REJECTED",
		(BYDFiOrderSource.Plan, 1) or (BYDFiOrderSource.Trailing, 0 or 1) => "NEW",
		(BYDFiOrderSource.Plan, 2) or (BYDFiOrderSource.Trailing, 4) => "CANCELED",
		(BYDFiOrderSource.Plan, 3) or (BYDFiOrderSource.Trailing, 2) => "FILLED",
		(BYDFiOrderSource.Plan, 4) => "EXPIRED",
		(BYDFiOrderSource.Plan, 5) or (BYDFiOrderSource.Trailing, 3) => "REJECTED",
		_ => throw new InvalidDataException($"Unknown BYDFi {Source} order state '{State}'."),
	};

	[JsonProperty("reduceOnly")]
	public bool ReduceOnly { get; init; }

	public bool IsReduceOnly => ReduceOnly || Direction is 2 or 4;

	[JsonProperty("updateTime")]
	public long UpdateTime { get; set; }

	[JsonProperty("createTime")]
	public long CreateTime { get; init; }
}

sealed class BYDFiOrderReceipt
{
	[JsonProperty("orderId")]
	public string OrderId { get; init; }

	[JsonProperty("ts")]
	public long Timestamp { get; init; }
}

sealed class BYDFiCancelResult
{
	[JsonProperty("orderId")]
	public string OrderId { get; init; }

	[JsonProperty("errorCode", Required = Required.Always)]
	public int ErrorCode { get; init; }

	[JsonProperty("errorMsg")]
	public string ErrorMessage { get; init; }
}

sealed class BYDFiBalance
{
	[JsonProperty("currency")]
	public string Asset { get; init; }

	[JsonProperty("cashBalance")]
	public string Balance { get; init; }

	[JsonProperty("frozenBalance")]
	public string Frozen { get; init; }

	[JsonProperty("positionMargin")]
	public string PositionMargin { get; init; }

	[JsonProperty("availableBalance")]
	public string AvailableBalance { get; init; }
}

sealed class BYDFiPosition
{
	[JsonProperty("symbol")]
	public string Contract { get; init; }

	[JsonIgnore]
	public string Symbol => Contract?.NormalizeSymbol();

	[JsonProperty("positionType")]
	public int PositionType { get; init; }

	[JsonIgnore]
	public string Side => PositionType switch
	{
		1 => "BUY",
		2 => "SELL",
		_ => throw new InvalidDataException($"Unknown BYDFi position type '{PositionType}'."),
	};

	[JsonProperty("holdVol")]
	public string Quantity { get; init; }

	[JsonProperty("holdAvgPrice")]
	public string AveragePrice { get; init; }

	[JsonProperty("markPrice")]
	public string MarkPrice { get; init; }

	[JsonProperty("liquidatePrice")]
	public string LiquidationPrice { get; init; }

	[JsonProperty("unRealizedPnl")]
	public string UnrealizedPnl { get; init; }

	[JsonProperty("openType")]
	public int OpenType { get; init; }

	[JsonProperty("leverage")]
	public int Leverage { get; init; }

	[JsonProperty("positionId")]
	public long Id { get; init; }
}

sealed class BYDFiUserTrade
{
	[JsonProperty("id")]
	public string Id { get; init; }

	[JsonProperty("orderId")]
	public string OrderId { get; init; }

	[JsonProperty("symbol")]
	public string Contract { get; init; }

	[JsonIgnore]
	public string Symbol => Contract?.NormalizeSymbol();

	[JsonProperty("timestamp")]
	public long Time { get; init; }

	[JsonProperty("price")]
	public string Price { get; init; }

	[JsonProperty("vol")]
	public string Quantity { get; init; }

	[JsonProperty("fee")]
	public string Fee { get; init; }

	[JsonProperty("feeCurrency")]
	public string FeeCurrency { get; init; }

	[JsonProperty("side")]
	public int Direction { get; init; }

	[JsonIgnore]
	public string Side => Direction.ToOrderSide();
}
