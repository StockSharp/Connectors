namespace StockSharp.OSLHK.Native;

sealed class RestClient(HttpMessageHandler handler) : IDisposable
{
	private readonly HttpClient _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
	{
		BaseAddress = new("https://trade-hk.osl.com/"),
		Timeout = TimeSpan.FromSeconds(15),
	};

	public Task<T> GetAsync<T>(string path, CancellationToken token)
		=> RequestAsync<T>(HttpMethod.Get, path, null, null, null, token);

	public Task<T> SendAsync<T>(HttpMethod method, string path, JObject body,
		SecureString key, SecureString secret, CancellationToken token)
	{
		if (key.IsEmpty() || secret.IsEmpty())
			throw new InvalidOperationException("OSL HK API credentials are required for private requests.");

		return RequestAsync<T>(method, path, body, key, secret, token);
	}

	private async Task<T> RequestAsync<T>(HttpMethod method, string path, JObject body,
		SecureString key, SecureString secret, CancellationToken token)
	{
		using var request = new HttpRequestMessage(method, path);
		var json = body?.ToString(Formatting.None) ?? string.Empty;
		if (body != null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");

		if (key != null)
		{
			var expires = DateTimeOffset.UtcNow.AddSeconds(15).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
			var data = Encoding.UTF8.GetBytes($"{method.Method}{path}{expires}{json}");
			var bytes = Convert.FromBase64String(secret.UnSecure());
			try
			{
				request.Headers.Add("api-expires", expires);
				request.Headers.Add("api-key", key.UnSecure());
				request.Headers.Add("api-signature", Convert.ToBase64String(HMACSHA512.HashData(bytes, data)));
			}
			finally
			{
				CryptographicOperations.ZeroMemory(bytes);
			}
		}

		using var response = await _client.SendAsync(request, token);
		var content = await response.Content.ReadAsStringAsync(token);
		if (!response.IsSuccessStatusCode)
		{
			string reason = null;
			try
			{
				var error = JObject.Parse(content);
				reason = (string)(error["error"] as JObject)?["message"] ?? (string)error["message"];
			}
			catch (JsonException)
			{
				// The gateway may return an HTML error page.
			}

			throw new HttpRequestException($"OSL HK {(int)response.StatusCode}: {reason ?? response.ReasonPhrase}", null, response.StatusCode);
		}

		using var reader = new JsonTextReader(new StringReader(content))
		{
			FloatParseHandling = FloatParseHandling.Decimal,
			DateParseHandling = DateParseHandling.None,
		};
		var value = JToken.ReadFrom(reader);
		if (value is JObject obj && obj["error"] is JObject failure)
			throw new InvalidOperationException($"OSL HK: {failure["message"]}");

		return value.ToObject<T>() ?? throw new InvalidDataException("Empty OSL HK response.");
	}

	public void Dispose() => _client.Dispose();
}

sealed record Instrument(string Symbol, string BaseAsset, string QuoteAsset, string Status, bool RetailAvailable,
	bool PiAvailable, decimal? TickSize, decimal? StepSize, decimal? MinQuantity, decimal? LimitMaxQuantity);

sealed record Ticker(string Symbol, decimal? Bid, decimal? Ask, decimal? LastPrice, decimal? BaseVolume,
	decimal? QuoteVolume, decimal? High, decimal? Low);

sealed record Book(string Symbol, long LastUpdateId, decimal[][] Bids, decimal[][] Asks);

sealed record PublicTrade(long TrdMatchId, string Symbol, string Side, decimal Price, decimal Size, DateTime TransactTime);

sealed record Balance(string Asset, decimal Total, decimal Available, long UpdateTime);

// Placement and cancellation use type/origQty. Queries return orderType/quantity.
sealed record SpotOrder(long Id, long OrderId, string ClientOrderId, string Symbol, string Side,
	string Type, string OrderType, string TimeInForce, decimal? Price, decimal? AvgPrice,
	decimal? OrigQty, decimal? Quantity, decimal ExecutedQty, string Status, string RejectReason, long UpdateTime);

sealed record Fill(long Id, long TradeId, long OrderId, string Symbol, string Side, decimal Qty,
	decimal Price, string FeeAsset, decimal? TransactFee, bool Maker, long TransactTime);
