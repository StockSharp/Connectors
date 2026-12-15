namespace StockSharp.Coinigy.Native;

using System.Dynamic;
using System.Security.Cryptography;

class HttpClient : BaseLogReceiver
{
	private readonly SecureString _key;
	private readonly HashAlgorithm _hasher;

	private readonly string _baseUrl;

	public HttpClient(string baseUrl, SecureString key, SecureString secret)
	{
		_baseUrl = baseUrl.ThrowIfEmpty(nameof(baseUrl)).TrimEnd('/');
		_key = key;
		_hasher = secret.IsEmpty() ? null : new HMACSHA256(secret.UnSecure().ASCII());
	}

	protected override void DisposeManaged()
	{
		_hasher?.Dispose();
		base.DisposeManaged();
	}

	// to get readable name after obfuscation
	public override string Name => nameof(Coinigy) + "_" + nameof(HttpClient);

	public async IAsyncEnumerable<Symbol> GetSymbolsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var url = CreateUrl("public/markets");

		for (var page = 1; ; page++)
		{
			var request = CreateRequest(Method.Get)
				.AddParameter("pageNumber", page)
				.AddParameter("pageSize", 500);

			var response = await GetResponseAsync(url, request, cancellationToken);

			if (response.Value<int>("currentPage") != page || response["result"] is not JArray symbols)
				throw new InvalidOperationException("Coinigy returned an unexpected market page.");

			foreach (var symbol in symbols)
			{
				cancellationToken.ThrowIfCancellationRequested();
				yield return symbol.DeserializeObject<Symbol>();
			}

			if (page >= response.Value<int>("totalPages"))
				yield break;
		}
	}

	public Task<IEnumerable<Ohlc>> GetCandlesAsync(string baseCurr, string quoteCurr, string exchange, string resolution, DateTime start, DateTime end, CancellationToken cancellationToken)
	{
		var url = CreateUrl($"private/exchanges/{exchange}/markets/{baseCurr}/{quoteCurr}/ohlc/{resolution}");
		var request = CreateRequest(Method.Get);

		request
			.AddParameter("StartDate", start)
			.AddParameter("EndDate", end);

		return MakeRequestAsync<IEnumerable<Ohlc>>(url, ApplySecret(request, url), cancellationToken);
	}

	public Task<IEnumerable<Account>> GetAccountsAsync(CancellationToken cancellationToken)
	{
		var url = CreateUrl("private/user/accounts");
		var request = CreateRequest(Method.Get);
		return MakeRequestAsync<IEnumerable<Account>>(url, ApplySecret(request, url), cancellationToken);
	}

	public Task<IEnumerable<Balance>> GetBalancesAsync(int authId, CancellationToken cancellationToken)
	{
		var url = CreateUrl($"private/user/accounts/{authId}/balances");
		var request = CreateRequest(Method.Get);
		return MakeRequestAsync<IEnumerable<Balance>>(url, ApplySecret(request, url), cancellationToken);
	}

	public Task<IEnumerable<Order>> GetOpenOrdersAsync(CancellationToken cancellationToken)
	{
		var url = CreateUrl("private/user/orders");
		var request = CreateRequest(Method.Get);
		return MakeRequestAsync<IEnumerable<Order>>(url, ApplySecret(request, url), cancellationToken);
	}

	public Task<Order> GetOrderInfoAsync(long orderId, CancellationToken cancellationToken)
	{
		var url = CreateUrl($"private/user/orders/{orderId}");
		var request = CreateRequest(Method.Get);
		return MakeRequestAsync<Order>(url, ApplySecret(request, url), cancellationToken);
	}

	public Task<Order> RegisterOrderAsync(int authId, string type, string baseCurr, string quoteCurr, string side, decimal? price, decimal volume, bool? conditionalOperator, decimal? conditionalPrice, CancellationToken cancellationToken)
	{
		var url = CreateUrl($"private/user/accounts/{authId}/orders/{type}");
		var request = CreateRequest(Method.Post);

		var body = (dynamic)new ExpandoObject();

		body.baseCurrCode = baseCurr;
		body.quoteCurrCode = quoteCurr;
		body.side = side;

		if (price != null)
			body.price = price.Value;

		body.quantity = volume;

		if (conditionalOperator != null)
			return body.conditionalOperator = conditionalOperator.Value ? "MoreThan" : "LessThan";

		if (conditionalPrice != null)
			body.conditionalPrice = conditionalPrice.Value;

		body.tradeType = "Exchange";

		return MakeRequestAsync<Order>(url, ApplySecret(request, url, (object)body), cancellationToken);
	}

	public Task CancelOrderAsync(int authId, long orderId, CancellationToken cancellationToken)
	{
		var url = CreateUrl($"private/user/accounts/{authId}/orders/{orderId}");
		var request = CreateRequest(Method.Delete);

		return MakeRequestAsync<object>(url, ApplySecret(request, url), cancellationToken);
	}

	private Uri CreateUrl(string methodName, string version = "v2/")
	{
		if (methodName.IsEmpty())
			throw new ArgumentNullException(nameof(methodName));

		return $"{_baseUrl}/api/{version}{methodName}".To<Uri>();
	}

	private static RestRequest CreateRequest(Method method)
	{
		return new RestRequest((string)null, method);
	}

	private static readonly JsonSerializerSettings _serializerSettings = JsonHelper.CreateJsonSerializerSettings();

	private RestRequest ApplySecret(RestRequest request, Uri url, object body = null)
	{
		if (request == null)
			throw new ArgumentNullException(nameof(request));

		var timeStamp = (int)DateTime.UtcNow.ToUnix();

		var encodedArgs = $"{_key.UnSecure()}{timeStamp}{request.Method.ToString().ToUpperInvariant()}{url.ToString().Remove(_baseUrl)}";

		if (body != null)
		{
			var bodyStr = JsonConvert.SerializeObject(body, _serializerSettings);
			encodedArgs += bodyStr;

			request.AddBodyAsStr(bodyStr);
		}

		var signature = _hasher
			.ComputeHash(encodedArgs.ASCII())
			.Digest()
			.ToLowerInvariant();

		request
			.AddHeader("X-API-KEY", _key.UnSecure())
			.AddParameter("X-API-TIMESTAMP", timeStamp, ParameterType.HttpHeader)
			.AddHeader("X-API-SIGN", signature);

		return request;
	}

	private async Task<JToken> GetResponseAsync(Uri url, RestRequest request, CancellationToken cancellationToken)
	{
		var response = (JToken)await request.InvokeAsync(url, this, this.AddVerboseLog, cancellationToken);

		if (response is JObject obj && (bool?)obj["success"] == false)
			throw new InvalidOperationException((string)obj["error"]);

		return response;
	}

	private async Task<T> MakeRequestAsync<T>(Uri url, RestRequest request, CancellationToken cancellationToken)
	{
		var response = await GetResponseAsync(url, request, cancellationToken);
		return (response is JObject obj ? obj["result"] ?? obj : response).DeserializeObject<T>();
	}
}
