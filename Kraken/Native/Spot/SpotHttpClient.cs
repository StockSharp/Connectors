namespace StockSharp.Kraken.Native.Spot;

using System.Security.Cryptography;

using StockSharp.Kraken.Native.Spot.Model;

class SpotHttpClient : BaseLogReceiver
{
	private readonly SecureString _key;
	private readonly HashAlgorithm _hasher;
	private readonly Lock _signLock = new();
	private readonly string _baseUrl;

	private long _nonce;

	public SpotHttpClient(SecureString key, SecureString secret, string restEndpoint)
	{
		_key = key;
		_hasher = secret.IsEmpty() ? null : new HMACSHA512(secret.UnSecure().Base64());
		_baseUrl = restEndpoint.ThrowIfEmpty(nameof(restEndpoint)).TrimEnd('/');

		_nonce = DateTime.UtcNow.Ticks;
	}

	protected override void DisposeManaged()
	{
		_hasher?.Dispose();
		base.DisposeManaged();
	}

	// to get readable name after obfuscation
	public override string Name => nameof(Kraken) + "_" + nameof(SpotHttpClient);

	public Task<Dictionary<string, AssetPair>> GetAssetPairs(string info, string pairs, CancellationToken cancellationToken)
	{
		var request = CreateRequest(Method.Get);

		if (info != null)
			request.AddParameter("info", info);

		if (pairs != null)
			request.AddParameter("pairs", pairs);

		return MakeRequest<Dictionary<string, AssetPair>>(CreateUrl("public/AssetPairs"), request, cancellationToken);
	}

	public async Task<(Dictionary<string, Ohlc[]> Data, long Last)> GetOhlc(string pair, int interval, long? since, CancellationToken cancellationToken)
	{
		if (pair.IsEmpty())
			throw new ArgumentNullException(nameof(pair));

		var request = CreateRequest(Method.Get);

		request.AddParameter("pair", pair);
		request.AddParameter("interval", interval);

		if (since != null)
			request.AddParameter("since", since.Value);

		var jo = await MakeRequest<JObject>(CreateUrl("public/OHLC"), request, cancellationToken);

		var data = new Dictionary<string, Ohlc[]>();
		long last = 0;

		if (jo != null)
		{
			if (jo.TryGetValue("last", out var lastToken))
			{
				last = lastToken.Value<long>();
				jo.Remove("last");
			}

			foreach (var prop in jo.Properties())
			{
				data[prop.Name] = prop.Value.ToObject<Ohlc[]>();
			}
		}

		return (data, last);
	}

	public async Task<(Dictionary<string, Trade[]> Data, long Last)> GetRecentTrades(string pair, long? since, CancellationToken cancellationToken)
	{
		var request = CreateRequest(Method.Get);

		request.AddParameter("pair", pair);

		if (since != null)
			request.AddParameter("since", since.Value);

		var jo = await MakeRequest<JObject>(CreateUrl("public/Trades"), request, cancellationToken);

		var data = new Dictionary<string, Trade[]>();
		long last = 0;

		if (jo != null)
		{
			if (jo.TryGetValue("last", out var lastToken))
			{
				last = lastToken.Value<long>();
				jo.Remove("last");
			}

			foreach (var prop in jo.Properties())
			{
				data[prop.Name] = prop.Value.ToObject<Trade[]>();
			}
		}

		return (data, last);
	}

	public Task<Dictionary<string, decimal>> GetAccountBalance(CancellationToken cancellationToken)
	{
		var uri = CreateUrl("private/Balance");
		var request = CreateRequest(Method.Post);
		return MakeRequest<Dictionary<string, decimal>>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public Task<OpenOrders> GetOpenOrders(bool includeTrades, string userRef, CancellationToken cancellationToken)
	{
		var uri = CreateUrl("private/OpenOrders");

		var request = CreateRequest(Method.Post);

		if (includeTrades)
			request.AddParameter("trades", "true");

		if (!userRef.IsEmpty())
			request.AddParameter("userref", userRef);

		return MakeRequest<OpenOrders>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public Task<ClosedOrders> GetClosedOrders(bool includeTrades, long? userRef, long? start, long? end, int? offset, string closeTime, CancellationToken cancellationToken)
	{
		var uri = CreateUrl("private/ClosedOrders");

		var request = CreateRequest(Method.Post);

		if (includeTrades)
			request.AddParameter("trades", "true");

		if (userRef != null)
			request.AddParameter("userref", userRef.Value);

		if (start != null)
			request.AddParameter("start", start.Value);

		if (end != null)
			request.AddParameter("end", end.Value);

		if (offset != null)
			request.AddParameter("ofs", offset.Value);

		if (!closeTime.IsEmpty())
			request.AddParameter("closetime", closeTime);

		return MakeRequest<ClosedOrders>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public Task<Dictionary<string, OrderInfo>> GetOrdersInfo(IEnumerable<string> transactionIds, bool includeTrades, long? userRef, CancellationToken cancellationToken)
	{
		if (transactionIds == null)
			throw new ArgumentNullException(nameof(transactionIds));

		var uri = CreateUrl("private/QueryOrders");

		var request = CreateRequest(Method.Post);

		if (includeTrades)
			request.AddParameter("trades", "true");

		if (userRef != null)
			request.AddParameter("userref", userRef.Value);

		request.AddParameter("txid", transactionIds.JoinComma());

		return MakeRequest<Dictionary<string, OrderInfo>>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public Task<Dictionary<string, PositionInfo>> GetOpenPositions(IEnumerable<string> transactionIds, bool doCalculations, CancellationToken cancellationToken)
	{
		if (transactionIds == null)
			throw new ArgumentNullException(nameof(transactionIds));

		var uri = CreateUrl("private/OpenPositions");

		var request =
			CreateRequest(Method.Post)
				.AddParameter("txid", transactionIds.JoinComma());

		if (doCalculations)
			request.AddParameter("docalcs", "true");

		return MakeRequest<Dictionary<string, PositionInfo>>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public async Task<string> AddOrder(string pair, string type, string orderType, decimal volume, decimal? price, decimal? price2, string leverage, string orderFlags, string startTime, double? expireTime, long? userRef, bool validate, CancellationToken cancellationToken)
	{
		var uri = CreateUrl("private/AddOrder");

		var request =
			CreateRequest(Method.Post)
				.AddParameter("pair", pair)
				.AddParameter("type", type)
				.AddParameter("ordertype", orderType);

		if (price != null)
			request.AddParameter("price", price.Value);

		if (price2 != null)
			request.AddParameter("price2", price2.Value);

		request.AddParameter("volume", volume);

		if (!leverage.IsEmpty())
			request.AddParameter("leverage", leverage);

		if (!orderFlags.IsEmpty())
			request.AddParameter("oflags", orderFlags);

		if (!startTime.IsEmpty())
			request.AddParameter("starttm", startTime);

		if (expireTime != null)
			request.AddParameter("expiretm", expireTime.Value);

		if (userRef != null)
			request.AddParameter("userref", userRef.Value);

		if (validate)
			request.AddParameter("validate", "true");

		dynamic response = await MakeRequest<object>(uri, ApplySecret(request, uri), cancellationToken);

		return (string)response.txid[0];
	}

	public Task CancelOrder(string transactionId, CancellationToken cancellationToken)
	{
		var uri = CreateUrl("private/CancelOrder");

		var request =
			CreateRequest(Method.Post)
				.AddParameter("txid", transactionId);

		return MakeRequest<object>(uri, ApplySecret(request, uri), cancellationToken);
	}

	public async Task<string> Withdraw(string currency, decimal volume, WithdrawInfo info, CancellationToken cancellationToken,
		string addressId = null, Guid? methodId = null)
	{
		if (info == null)
			throw new ArgumentNullException(nameof(info));

		if (info.Type != WithdrawTypes.Crypto)
			throw new NotSupportedException(LocalizedStrings.WithdrawTypeNotSupported.Put(info.Type));

		if (addressId.IsEmpty() || methodId is null || methodId == Guid.Empty || info.CryptoAddress.IsEmpty())
			throw new ArgumentException("Kraken requires a verified address ID, method ID and matching crypto address.", nameof(info));

		var uri = CreateUrl("withdrawals", "funding/v1/");
		var nonce = Interlocked.Increment(ref _nonce).ToString(System.Globalization.CultureInfo.InvariantCulture);
		var payload = JsonConvert.SerializeObject(new
		{
			scope = new { method_id = methodId.Value },
			address_id = addressId,
			expected_address = info.CryptoAddress,
			amount = new
			{
				asset_amount = new
				{
					asset = new { @class = "currency", name = currency },
					amount = volume.ToString(System.Globalization.CultureInfo.InvariantCulture),
				},
			},
		});

		var request = new RestRequest((string)null, Method.Post);
		request.AddBodyAsStr(payload);
		request.AddHeader("API-Nonce", nonce);
		Sign(request, uri, nonce, payload);

		dynamic response = await request.InvokeAsync(uri, this, this.AddVerboseLog, cancellationToken);
		return (string)response.withdrawal_id ?? throw new InvalidOperationException("Kraken returned no withdrawal ID.");
	}

	private Url CreateUrl(string methodName, string version = "0/")
	{
		if (methodName.IsEmpty())
			throw new ArgumentNullException(nameof(methodName));

		return new Url($"{_baseUrl}/{version}{methodName}");
	}

	private RestRequest CreateRequest(Method method)
	{
		var request = new RestRequest((string)null, method);

		if (method == Method.Post)
			request.AddParameter("nonce", Interlocked.Increment(ref _nonce));

		return request;
	}

	private RestRequest ApplySecret(RestRequest request, Url url)
	{
		if (request == null)
			throw new ArgumentNullException(nameof(request));

		var nonce = request.Parameters.First(p => p.Name == "nonce").Value.ToString();

		var encodedArgs = request
			.Parameters
			.Where(p => p.Type == ParameterType.GetOrPost && p.Value != null)
			.Select(p => $"{p.Name}={p.Value.ToString().EncodeUrl().UrlEncodeToUpperCase()}")
			.JoinAnd();

		return Sign(request, url, nonce, encodedArgs);
	}

	private RestRequest Sign(RestRequest request, Uri url, string nonce, string encodedArgs)
	{
		var urlBytes = url.AbsolutePath.UTF8();
		var dataBytes = SHA256.HashData((nonce + encodedArgs).UTF8());

		var buffer = new byte[urlBytes.Length + dataBytes.Length];
		Buffer.BlockCopy(urlBytes, 0, buffer, 0, urlBytes.Length);
		Buffer.BlockCopy(dataBytes, 0, buffer, urlBytes.Length, dataBytes.Length);

		string signature;
		using (_signLock.EnterScope())
			signature = _hasher.ComputeHash(buffer).Base64();

		request
			.AddHeader("API-Key", _key.UnSecure())
			.AddHeader("API-Sign", signature);

		return request;
	}

	private async Task<T> MakeRequest<T>(Uri url, RestRequest request, CancellationToken cancellationToken)
	{
		dynamic obj = await request.InvokeAsync(url, this, this.AddVerboseLog, cancellationToken);

		var error = (JArray)obj.error;

		if (error == null || error.Count == 0)
			return ((JToken)obj.result).DeserializeObject<T>();

		throw new InvalidOperationException((string)error[0]);
	}
}
