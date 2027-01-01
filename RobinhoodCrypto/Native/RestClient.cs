namespace StockSharp.RobinhoodCrypto.Native;

using System.Security.Cryptography;
using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

sealed class RestClient : IDisposable
{
	private sealed record Page<T>(T[] Results, string Next);

	private static readonly Uri _base = new("https://trading.robinhood.com/api/v2/crypto/");
	private static readonly JsonSerializerSettings _settings = new()
	{
		ContractResolver = new DefaultContractResolver { NamingStrategy = new SnakeCaseNamingStrategy() },
		FloatParseHandling = FloatParseHandling.Decimal,
		DateTimeZoneHandling = DateTimeZoneHandling.Utc,
	};

	private readonly SecureString _key;
	private readonly Ed25519PrivateKeyParameters _signingKey;
	private readonly HttpClient _client;

	public RestClient(SecureString key, SecureString secret, HttpMessageHandler handler)
	{
		var seed = secret.UnSecure().Base64();
		try
		{
			if (seed.Length != Ed25519PrivateKeyParameters.KeySize)
				throw new ArgumentException("Expected a Base64-encoded 32-byte Ed25519 seed.", nameof(secret));

			_signingKey = new(seed, 0);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(seed);
		}

		_key = key.Copy();
		_client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, handler == null)
		{
			Timeout = TimeSpan.FromSeconds(15),
		};
	}

	public async Task<List<T>> GetAsync<T>(string path, CancellationToken token)
	{
		var first = new Uri(_base, path);
		var uri = first;
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var results = new List<T>();

		while (true)
		{
			if (uri.GetLeftPart(UriPartial.Path) != first.GetLeftPart(UriPartial.Path) ||
				uri.Fragment.Length != 0 || !visited.Add(uri.PathAndQuery))
				throw new InvalidDataException("Invalid Robinhood Crypto pagination link.");

			var page = await RequestAsync<Page<T>>(HttpMethod.Get, uri, null, token);
			results.AddRange(page.Results ?? throw new InvalidDataException("Missing Robinhood Crypto results."));
			if (page.Next.IsEmpty())
				return results;

			uri = new(uri, page.Next);
		}
	}

	public Task<CryptoOrder> PostAsync(string path, JObject body, CancellationToken token)
		=> RequestAsync<CryptoOrder>(HttpMethod.Post, new Uri(_base, path), body, token);

	private async Task<T> RequestAsync<T>(HttpMethod method, Uri uri, JObject body, CancellationToken token)
	{
		if (!_base.IsBaseOf(uri) || !uri.UserInfo.IsEmpty())
			throw new InvalidDataException("Unexpected Robinhood Crypto destination.");

		using var request = new HttpRequestMessage(method, uri);
		var json = body?.ToString(Formatting.None) ?? string.Empty;
		if (body != null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");

		var key = _key.UnSecure();
		var timestamp = ((long)DateTime.UtcNow.ToUnix()).ToString(CultureInfo.InvariantCulture);
		var bytes = Encoding.UTF8.GetBytes($"{key}{timestamp}{uri.PathAndQuery}{method.Method}{json}");
		try
		{
			var signer = new Ed25519Signer();
			signer.Init(true, _signingKey);
			signer.BlockUpdate(bytes, 0, bytes.Length);
			request.Headers.Add("x-api-key", key);
			request.Headers.Add("x-timestamp", timestamp);
			request.Headers.Add("x-signature", signer.GenerateSignature().Base64());
		}
		finally
		{
			CryptographicOperations.ZeroMemory(bytes);
		}

		using var response = await _client.SendAsync(request, token);
		response.EnsureSuccessStatusCode();
		var content = await response.Content.ReadAsStringAsync(token);
		return JsonConvert.DeserializeObject<T>(content, _settings) ?? throw new InvalidDataException("Empty Robinhood Crypto response.");
	}

	public void Dispose()
	{
		_client.Dispose();
		_key.Dispose();
	}
}
