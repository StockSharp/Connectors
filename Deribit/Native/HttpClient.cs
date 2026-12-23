namespace StockSharp.Deribit.Native;

class HttpClient(Uri endpoint) : BaseLogReceiver
{
	private const string _version = "v2";

	// to get readable name after obfuscation
	public override string Name => nameof(Deribit) + "_" + nameof(HttpClient);

	public Task<IEnumerable<DeribitCurrency>> GetCurrencies(CancellationToken cancellationToken)
	{
		return MakeRequest<IEnumerable<DeribitCurrency>>(CreateUrl("public/get_currencies"), CreateRequest(Method.Get), cancellationToken);
	}

	public async Task<IEnumerable<Symbol>> GetInstruments(string currency, CancellationToken cancellationToken)
	{
		var instruments = await MakeRequest<Symbol[]>(CreateUrl("public/get_instruments"),
			CreateRequest(Method.Get).AddParameter("currency", currency), cancellationToken);

		// The instrument catalogue only supplies the base currency. The option summary identifies
		// the dated underlying used for pricing, including weekly and daily expiries.
		if (instruments.Any(symbol => symbol.Kind == "option" && symbol.UnderlyingIndex.IsEmpty()))
		{
			var summaries = await MakeRequest<Symbol[]>(CreateUrl("public/get_book_summary_by_currency"),
				CreateRequest(Method.Get).AddParameter("currency", currency).AddParameter("kind", "option"), cancellationToken);
			var byName = summaries.ToDictionary(summary => summary.Instrument, summary => summary.UnderlyingIndex, StringComparer.OrdinalIgnoreCase);

			foreach (var symbol in instruments)
			{
				if (symbol.Kind == "option" && byName.TryGetValue(symbol.Instrument, out var underlying) && !underlying.IsEmpty())
					symbol.UnderlyingIndex = underlying;
			}
		}

		return instruments;
	}

	private sealed class TradePage
	{
		[JsonProperty("trades", Required = Required.Always)]
		public Trade[] Trades { get; set; }

		[JsonProperty("has_more", Required = Required.Always)]
		public bool HasMore { get; set; }
	}

	public async IAsyncEnumerable<Trade> GetTrades(string instrument, DateTime from, DateTime to, long left,
		TimeSpan interval, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
	{
		long? next = null;

		while (left > 0 && from <= to)
		{
			var request = CreateRequest(Method.Get)
				.AddParameter("instrument_name", instrument)
				.AddParameter("sorting", "asc")
				.AddParameter("count", Math.Min(1000L, left))
				.AddParameter("end_timestamp", (long)to.ToUnix(false));

			// A page can end in the middle of a millisecond. Both bounds are inclusive.
			if (next is long seq)
				request.AddParameter("start_seq", seq);
			else
				request.AddParameter("start_timestamp", (long)from.ToUnix(false));

			var page = await MakeRequest<TradePage>(CreateUrl("public/get_last_trades_by_instrument"), request, cancellationToken);
			var previous = next;

			foreach (var trade in page.Trades.OrderBy(t => t.TradeSeq))
			{
				if (trade.TradeSeq < next)
					continue;

				next = checked(trade.TradeSeq + 1);
				if (trade.TimeStamp < from)
					continue;
				if (trade.TimeStamp > to)
					yield break;

				yield return trade;
				if (--left == 0)
					yield break;
			}

			if (!page.HasMore)
				yield break;
			if (next == previous)
				throw new InvalidOperationException("Deribit returned no new trade sequence numbers.");

			await interval.Delay(cancellationToken);
		}
	}

	public async Task<IEnumerable<Ohlc>> GetCandles(string instrument, long? start, long? end, string resolution, CancellationToken cancellationToken)
	{
		var request = CreateRequest(Method.Get);

		request
			.AddParameter("instrument_name", instrument)
			.AddParameter("start_timestamp", start.Value)
			.AddParameter("end_timestamp", end.Value)
			.AddParameter("resolution", resolution);

		dynamic response = await MakeRequest<object>(CreateUrl("public/get_tradingview_chart_data"), request, cancellationToken);

		var open = ((JArray)response.open).DeserializeObject<double[]>();
		var high = ((JArray)response.high).DeserializeObject<double[]>();
		var low = ((JArray)response.low).DeserializeObject<double[]>();
		var close = ((JArray)response.close).DeserializeObject<double[]>();
		var volume = ((JArray)response.volume).DeserializeObject<double[]>();
		var ticks = ((JArray)response.ticks).DeserializeObject<long[]>();
		//var status = ((JArray)response.status).DeserializeObject<string[]>();

		var candles = new List<Ohlc>();

		for (int i = 0; i < open.Length; i++)
		{
			//if (status[i] == "no_data")
			//	continue;

			candles.Add(new Ohlc
			{
				Open = open[i],
				High = high[i],
				Low = low[i],
				Close = close[i],
				Volume = volume[i],
				Tick = ticks[i],
			});
		}

		return candles;
	}

	private Uri CreateUrl(string methodName)
	{
		if (methodName.IsEmpty())
			throw new ArgumentNullException(nameof(methodName));

		return new Uri(endpoint, $"api/{_version}/{methodName}");
	}

	private static RestRequest CreateRequest(Method method)
	{
		return new RestRequest((string)null, method);
	}

	private async Task<T> MakeRequest<T>(Uri url, RestRequest request, CancellationToken cancellationToken)
	{
		dynamic obj = await request.InvokeAsync(url, this, this.AddVerboseLog, cancellationToken);

		if (obj is JObject result && result["error"] is JObject error)
			throw new InvalidOperationException((string)error["message"] ?? error.ToString());

		if (obj is JObject && obj.success == false)
			throw new InvalidOperationException((string)obj.message);

		return ((JToken)obj.result).DeserializeObject<T>();
	}
}
