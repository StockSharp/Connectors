namespace StockSharp.BYDFi.Native;

using Ecng.Net;

sealed partial class BYDFiRestClient : BaseLogReceiver
{
	private sealed class RateGate : IDisposable
	{
		private readonly SemaphoreSlim _sync = new(1, 1);
		private readonly TimeSpan _interval;
		private DateTime _nextRequest;

		public RateGate(TimeSpan interval) => _interval = interval;

		public async ValueTask WaitAsync(
			CancellationToken cancellationToken)
		{
			await _sync.WaitAsync(cancellationToken);
			try
			{
				var delay = _nextRequest - DateTime.UtcNow;
				if (delay > TimeSpan.Zero)
					await Task.Delay(delay, cancellationToken);
				_nextRequest = DateTime.UtcNow + _interval;
			}
			finally
			{
				_sync.Release();
			}
		}

		public void Dispose() => _sync.Dispose();
	}

	private const int _maximumReadAttempts = 4;
	private const int _maximumResponseBytes = 16 * 1024 * 1024;
	private readonly Uri _endpoint;
	private readonly HttpClient _http = new(new HttpRateLimitHandler(new HttpClientHandler
	{
		AllowAutoRedirect = false,
		AutomaticDecompression = DecompressionMethods.GZip |
			DecompressionMethods.Deflate,
	}));
	private readonly string _apiKey;
	private readonly byte[] _apiSecret;
	private readonly RateGate _rateGate = new(TimeSpan.FromMilliseconds(60));
	private readonly RateGate _privateRateGate = new(TimeSpan.FromMilliseconds(105));
	private readonly RateGate _orderRateGate = new(TimeSpan.FromMilliseconds(510));
	private readonly JsonSerializerSettings _jsonSettings = new()
	{
		DateParseHandling = DateParseHandling.None,
		FloatParseHandling = FloatParseHandling.Decimal,
		NullValueHandling = NullValueHandling.Ignore,
		Formatting = Formatting.None,
		Culture = CultureInfo.InvariantCulture,
	};

	public BYDFiRestClient(string endpoint, SecureString key,
		SecureString secret)
	{
		_endpoint = ValidateEndpoint(endpoint);
		_apiKey = key.IsEmpty() ? null : key.UnSecure().Trim();
		var secretText = secret.IsEmpty() ? null : secret.UnSecure().Trim();
		if (_apiKey.IsEmpty() != secretText.IsEmpty())
			throw new ArgumentException(
				"BYDFi API key and secret must be configured together.");
		if (!secretText.IsEmpty())
			_apiSecret = Encoding.UTF8.GetBytes(secretText);
		_http.DefaultRequestHeaders.UserAgent.ParseAdd(
			"StockSharp-BYDFi-Connector/1.0");
		_http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
		_http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
		_http.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip");
		_http.DefaultRequestHeaders.AcceptEncoding.ParseAdd("deflate");
	}

	public override string Name => "BYDFi_REST";

	public bool IsPrivateAvailable => !_apiKey.IsEmpty();

	protected override void DisposeManaged()
	{
		_http.Dispose();
		_rateGate.Dispose();
		_privateRateGate.Dispose();
		_orderRateGate.Dispose();
		if (_apiSecret is not null)
			CryptographicOperations.ZeroMemory(_apiSecret);
		base.DisposeManaged();
	}

	public ValueTask<BYDFiProduct[]> GetProductsAsync(
		CancellationToken cancellationToken)
		=> SendPublicAsync<BYDFiProduct[]>(HttpMethod.Get,
			"/v1/contract/detail", null, cancellationToken);

	public ValueTask<BYDFiTicker> GetTickerAsync(string symbol, CancellationToken cancellationToken)
		=> SendPublicAsync<BYDFiTicker>(HttpMethod.Get, "/v1/contract/ticker",
			new BYDFiQueryBuilder().Add("symbol", symbol.ToContract()).ToString(), cancellationToken);

	public ValueTask<BYDFiOrderBook> GetOrderBookAsync(string symbol, int depth, CancellationToken cancellationToken)
		=> SendPublicAsync<BYDFiOrderBook>(HttpMethod.Get, $"/v1/contract/depth/{symbol.ToContract().DataEscape()}",
			new BYDFiQueryBuilder().Add("limit", NormalizeRestDepth(depth)).ToString(), cancellationToken);

	public async ValueTask<BYDFiPublicTrade[]> GetPublicTradesAsync(string symbol, int limit, CancellationToken cancellationToken)
	{
		var trades = await SendPublicAsync<BYDFiPublicTrade[]>(HttpMethod.Get, $"/v1/contract/deals/{symbol.ToContract().DataEscape()}",
			new BYDFiQueryBuilder().Add("limit", Math.Clamp(limit, 1, 100)).ToString(), cancellationToken);

		foreach (var trade in trades)
			trade.Symbol = symbol;

		return trades;
	}

	public async ValueTask<BYDFiKline[]> GetCandlesAsync(string symbol,
		TimeSpan timeFrame, DateTime? from, DateTime? to, int limit,
		CancellationToken cancellationToken)
	{
		limit = limit.Min(1500).Max(1);
		var end = (to ?? DateTime.UtcNow).ToUniversalTime();
		var start = (from ?? end - TimeSpan.FromTicks(
			timeFrame.Ticks * limit)).ToUniversalTime();
		if (start > end)
			(start, end) = (end, start);
		var response = await SendPublicAsync<BYDFiKlineColumns>(HttpMethod.Get,
			$"/v1/contract/kline/{symbol.ToContract().DataEscape()}",
			new BYDFiQueryBuilder()
				.Add("interval", timeFrame.ToInterval())
				.Add("start", new DateTimeOffset(start).ToUnixTimeSeconds())
				.Add("end", new DateTimeOffset(end).ToUnixTimeSeconds()).ToString(), cancellationToken);
		return response.Rows(symbol)
			.Where(item => item?.OpenTime.ToUtcTime() is DateTime time &&
				time >= start && time <= end)
			.OrderBy(static item => item.OpenTime.ToLong())
			.TakeLast(limit)
			.ToArray();
	}

	private static long? ToTimestamp(DateTime? value)
		=> value is DateTime time
			? new DateTimeOffset(time.ToUniversalTime())
				.ToUnixTimeMilliseconds()
			: null;

	private static int NormalizeRestDepth(int value)
	{
		var supported = new[] { 5, 10, 20, 50, 100, 500, 1000 };
		value = value.Max(1);
		return supported.FirstOrDefault(item => item >= value, 1000);
	}

	private string Serialize<TRequest>(TRequest request)
	{
		ArgumentNullException.ThrowIfNull(request);
		return JsonConvert.SerializeObject(request, _jsonSettings);
	}

	private ValueTask<TResponse> SendPublicAsync<TResponse>(
		HttpMethod method, string path, string query,
		CancellationToken cancellationToken)
		=> SendAsync<TResponse>(method, path, query, null, false,
			cancellationToken);

	private ValueTask<TResponse> SendPrivateAsync<TResponse>(
		HttpMethod method, string path, string query, string body,
		CancellationToken cancellationToken)
	{
		EnsurePrivateAvailable();
		if (!query.IsEmpty())
			query = string.Join("&", query.Split('&').Order(StringComparer.Ordinal));

		return SendAsync<TResponse>(method, path, query, body, true,
			cancellationToken);
	}

	private async ValueTask<TResponse> SendAsync<TResponse>(
		HttpMethod method, string path, string query, string body,
		bool isPrivate, CancellationToken cancellationToken)
	{
		var queryString = query.IsEmpty() ? string.Empty : $"?{query}";
		var isRead = method == HttpMethod.Get;
		for (var attempt = 0; ; attempt++)
		{
			if (isPrivate)
				await (isRead ? _privateRateGate : _orderRateGate).WaitAsync(cancellationToken);
			else
				await _rateGate.WaitAsync(cancellationToken);
			using var request = new HttpRequestMessage(method,
				new Uri(_endpoint, (path + queryString).TrimStart('/')));
			if (!body.IsEmpty())
				request.Content = new StringContent(body, Encoding.UTF8,
					"application/json");
			if (isPrivate)
				AddAuthentication(request, query, body);
			using var response = await _http.SendAsync(request,
				HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			var responseBody = await ReadBodyAsync(response.Content,
				cancellationToken);
			if (isRead && attempt < _maximumReadAttempts - 1 &&
				IsTransient(response.StatusCode))
			{
				await DelayRetryAsync(response, attempt, cancellationToken);
				continue;
			}
			return DeserializeResponse<TResponse>(response.StatusCode,
				responseBody);
		}
	}

	private void AddAuthentication(HttpRequestMessage request, string query,
		string body)
	{
		var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
			.ToString(CultureInfo.InvariantCulture);
		var prehash = _apiKey + timestamp + (query ?? string.Empty) +
			(body ?? string.Empty);
		var signature = HMACSHA256.HashData(_apiSecret,
			Encoding.UTF8.GetBytes(prehash));
		try
		{
			request.Headers.TryAddWithoutValidation("ApiKey", _apiKey);
			request.Headers.TryAddWithoutValidation("Request-Time",
				timestamp);
			request.Headers.TryAddWithoutValidation("Signature",
				Convert.ToHexString(signature).ToLowerInvariant());
		}
		finally
		{
			CryptographicOperations.ZeroMemory(signature);
		}
	}

	private TResponse DeserializeResponse<TResponse>(HttpStatusCode status,
		string body)
	{
		BYDFiResponse<TResponse> response = null;
		try
		{
			if (!body.IsEmpty())
				response = JsonConvert.DeserializeObject<
					BYDFiResponse<TResponse>>(body, _jsonSettings);
		}
		catch (JsonException error)
		{
			throw new InvalidDataException(
				"BYDFi returned an unexpected response shape.", error);
		}
		if ((int)status is < 200 or >= 300 || response is null || response.Success == false ||
			(response.Code != 200 && !(response.Code == 0 && response.Success == true)))
			throw CreateApiError(status, response?.Code, response?.Message,
				body);
		return response.Data;
	}

	private static Exception CreateApiError(HttpStatusCode status, int? code,
		string message, string body)
	{
		if (message.IsEmpty())
		{
			message = body?.Trim();
			if (message?.Length > 512)
				message = message[..512];
		}
		if (message.IsEmpty())
			message = "The API rejected the request.";
		return new BYDFiApiException(status, code,
			$"BYDFi HTTP {(int)status} ({code?.ToString() ?? "unknown"}): " +
			message);
	}

	private void EnsurePrivateAvailable()
	{
		if (!IsPrivateAvailable)
			throw new InvalidOperationException(
				"BYDFi API key and secret are required for private operations.");
	}

	private static Uri ValidateEndpoint(string value)
	{
		value = value.ThrowIfEmpty(nameof(value)).Trim().TrimEnd('/') + "/";
		if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
			!endpoint.Scheme.EqualsIgnoreCase(Uri.UriSchemeHttps))
			throw new ArgumentException(
				"BYDFi REST endpoint must be an absolute HTTPS URI.",
				nameof(value));
		return endpoint;
	}

	private static bool IsTransient(HttpStatusCode status)
		=> status is (HttpStatusCode)429 or (HttpStatusCode)510 ||
			(int)status >= 500;

	private static async ValueTask DelayRetryAsync(
		HttpResponseMessage response, int attempt,
		CancellationToken cancellationToken)
	{
		var delay = response.Headers.RetryAfter?.Delta ??
			(response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ??
			TimeSpan.FromMilliseconds(500 * (1 << attempt));
		if (delay < TimeSpan.Zero)
			delay = TimeSpan.Zero;
		if (delay > TimeSpan.FromSeconds(10))
			delay = TimeSpan.FromSeconds(10);
		await Task.Delay(delay, cancellationToken);
	}

	private static async ValueTask<string> ReadBodyAsync(HttpContent content,
		CancellationToken cancellationToken)
	{
		if (content.Headers.ContentLength is > _maximumResponseBytes)
			throw new InvalidDataException(
				"BYDFi response exceeds the 16 MiB safety limit.");
		await using var source = await content.ReadAsStreamAsync(
			cancellationToken);
		using var target = new MemoryStream();
		var buffer = new byte[8192];
		while (true)
		{
			var read = await source.ReadAsync(buffer, cancellationToken);
			if (read == 0)
				break;
			if (target.Length + read > _maximumResponseBytes)
				throw new InvalidDataException(
					"BYDFi response exceeds the 16 MiB safety limit.");
			target.Write(buffer, 0, read);
		}
		return Encoding.UTF8.GetString(target.ToArray());
	}
}
