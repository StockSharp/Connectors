namespace StockSharp.BYDFi.Native.Model;

sealed class BYDFiProduct
{
	[JsonProperty("symbol")]
	public string Contract { get; init; }

	[JsonIgnore]
	public string Symbol => Contract?.NormalizeSymbol();

	[JsonProperty("baseCoin")]
	public string BaseAsset { get; init; }

	[JsonProperty("quoteCoin")]
	public string QuoteAsset { get; init; }

	[JsonProperty("settleCoin")]
	public string MarginAsset { get; init; }

	[JsonProperty("contractSize")]
	public decimal ContractSize { get; init; }

	[JsonProperty("minVol")]
	public decimal? MinimumVolume { get; init; }

	[JsonProperty("maxVol")]
	public decimal? MaximumVolume { get; init; }

	[JsonProperty("priceScale")]
	public int PricePrecision { get; init; }

	[JsonProperty("priceUnit")]
	public decimal PriceStep { get; init; }

	[JsonProperty("volUnit")]
	public decimal VolumeStep { get; init; }

	[JsonProperty("state")]
	public int? State { get; init; }
}

[JsonConverter(typeof(BYDFiLevelConverter))]
sealed class BYDFiLevel
{
	public decimal Price { get; init; }

	public decimal Volume { get; init; }
}

sealed class BYDFiOrderBook
{
	public string Symbol { get; set; }

	[JsonProperty("timestamp")]
	public long EventTime { get; set; }

	[JsonProperty("asks")]
	public BYDFiLevel[] Asks { get; init; }

	[JsonProperty("bids")]
	public BYDFiLevel[] Bids { get; init; }
}

sealed class BYDFiTicker
{
	[JsonProperty("symbol")]
	public string Symbol { get; init; }

	[JsonProperty("high24Price")]
	public decimal? High { get; init; }

	[JsonProperty("lower24Price")]
	public decimal? Low { get; init; }

	[JsonProperty("lastPrice")]
	public decimal? Last { get; init; }

	[JsonProperty("volume24")]
	public decimal? Volume { get; init; }

	[JsonProperty("timestamp")]
	public long Time { get; init; }

	[JsonProperty("fairPrice")]
	public decimal? FairPrice { get; init; }

	[JsonProperty("indexPrice")]
	public decimal? IndexPrice { get; init; }

	[JsonProperty("bid1")]
	public decimal? Bid { get; init; }

	[JsonProperty("ask1")]
	public decimal? Ask { get; init; }
}

sealed class BYDFiPublicTrade
{
	[JsonProperty("i")]
	public string Id { get; init; }

	[JsonIgnore]
	public string Symbol { get; set; }

	[JsonProperty("p")]
	public decimal Price { get; init; }

	[JsonProperty("v")]
	public decimal Quantity { get; init; }

	[JsonProperty("T")]
	public int Side { get; init; }

	[JsonProperty("t")]
	public long Time { get; init; }
}

sealed class BYDFiKlineColumns
{
	public long[] Time { get; init; }
	public string[] Open { get; init; }
	public string[] High { get; init; }
	public string[] Low { get; init; }
	public string[] Close { get; init; }
	public string[] Vol { get; init; }

	public IEnumerable<BYDFiKline> Rows(string symbol)
	{
		if (Time is null || Open?.Length != Time.Length || High?.Length != Time.Length ||
			Low?.Length != Time.Length || Close?.Length != Time.Length || Vol?.Length != Time.Length)
			throw new InvalidDataException("BYDFi returned inconsistent candle columns.");

		for (var i = 0; i < Time.Length; i++)
			yield return new BYDFiKline
			{
				Symbol = symbol,
				OpenTime = checked(Time[i] * 1000).ToString(CultureInfo.InvariantCulture),
				Open = Open[i],
				High = High[i],
				Low = Low[i],
				Close = Close[i],
				Volume = Vol[i],
			};
	}
}

sealed class BYDFiKline
{
	public string Interval { get; init; }

	[JsonProperty("symbol")]
	public string Symbol { get; init; }

	[JsonIgnore]
	public string OpenTime { get; init; }

	[JsonProperty("t")]
	private long OpenSeconds { init => OpenTime = checked(value * 1000).ToString(CultureInfo.InvariantCulture); }

	[JsonProperty("o")]
	public string Open { get; init; }

	[JsonProperty("h")]
	public string High { get; init; }

	[JsonProperty("l")]
	public string Low { get; init; }

	[JsonProperty("c")]
	public string Close { get; init; }

	[JsonProperty("q")]
	public string Volume { get; init; }
}

sealed class BYDFiLevelConverter : JsonConverter<BYDFiLevel>
{
	public override BYDFiLevel ReadJson(JsonReader reader, Type objectType,
		BYDFiLevel existingValue, bool hasExistingValue,
		JsonSerializer serializer)
	{
		_ = objectType;
		_ = existingValue;
		_ = hasExistingValue;
		_ = serializer;
		if (reader.TokenType == JsonToken.Null)
			return null;
		if (reader.TokenType != JsonToken.StartArray)
			throw new JsonSerializationException(
				"BYDFi book level must be an array.");
		if (!reader.Read())
			throw new JsonSerializationException(
				"BYDFi book level ended before price.");
		var price = BYDFiJsonReader.ReadDecimal(reader);
		if (!reader.Read())
			throw new JsonSerializationException(
				"BYDFi book level ended before volume.");
		var volume = BYDFiJsonReader.ReadDecimal(reader);
		while (reader.Read() && reader.TokenType != JsonToken.EndArray)
			reader.Skip();
		return new() { Price = price, Volume = volume };
	}

	public override void WriteJson(JsonWriter writer, BYDFiLevel value,
		JsonSerializer serializer)
	{
		_ = serializer;
		if (value is null)
		{
			writer.WriteNull();
			return;
		}
		writer.WriteStartArray();
		writer.WriteValue(value.Price);
		writer.WriteValue(value.Volume);
		writer.WriteEndArray();
	}
}
