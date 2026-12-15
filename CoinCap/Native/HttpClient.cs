namespace StockSharp.CoinCap.Native;

class HttpClient : BaseLogReceiver
{
	private readonly string _baseUrl;
	private readonly SecureString _token;
	private const string _version = "v3";

	public HttpClient(string address, SecureString token)
	{
		if (address.IsEmpty())
			throw new ArgumentNullException(nameof(address));

		if (token.IsEmpty())
			throw new ArgumentNullException(nameof(token));

		_baseUrl = $"https://{address}";
		_token = token;
	}

	// to get readable name after obfuscation
	public override string Name => nameof(CoinCap) + "_" + nameof(HttpClient);

	public async IAsyncEnumerable<Asset> GetAssetsAsync(string search, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
	{
		const int limit = 2000;
		string first = null;

		for (var offset = 0; ; offset += limit)
		{
			var url = CreateUrl("assets");
			url.QueryString.Append("limit", limit).Append("offset", offset);

			if (!search.IsEmpty())
				url.QueryString.Append("search", search);

			var page = await MakeRequestAsync<Asset[]>(url, CreateRequest(Method.Get), cancellationToken);

			if (page.Length == 0 || (first != null && page[0].Slug == first))
				yield break;

			first = page[0].Slug;

			foreach (var asset in page)
				yield return asset;

			if (page.Length < limit)
				yield break;
		}
	}

	public Task<IEnumerable<Ohlc>> GetCandlesAsync(string asset, string interval, DateTime? start, DateTime? end, CancellationToken cancellationToken)
		=> MakeRequestAsync<IEnumerable<Ohlc>>(CreateCandlesUrl(asset, interval, start, end), CreateRequest(Method.Get), cancellationToken);

	internal Uri CreateCandlesUrl(string asset, string interval, DateTime? start, DateTime? end)
	{
		var url = CreateUrl($"ta/{Uri.EscapeDataString(asset)}/candlesticks");
		var qs = url.QueryString.Append("interval", interval);

		if (start is { } from)
			qs.Append("start", (long)from.ToUnix(false));

		if (end is { } to)
			qs.Append("end", (long)to.ToUnix(false));

		return url;
	}

	private Url CreateUrl(string methodName, string version = _version)
	{
		if (methodName.IsEmpty())
			throw new ArgumentNullException(nameof(methodName));

		return new Url($"{_baseUrl}/{version}/{methodName}");
	}

	private RestRequest CreateRequest(Method method)
	{
		var request = new RestRequest((string)null, method);
		request.SetBearer(_token);
		return request;
	}

	private async Task<T> MakeRequestAsync<T>(Uri url, RestRequest request, CancellationToken cancellationToken)
	{
		dynamic obj = await request.InvokeAsync(url, this, this.AddVerboseLog, cancellationToken);

		if (obj is JObject)
		{
			if (obj.error != null)
				throw new InvalidOperationException((string)obj.error);

			if (obj.data != null)
				obj = obj.data;
		}

		return ((JToken)obj).DeserializeObject<T>();
	}
}