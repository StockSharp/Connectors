namespace StockSharp.CoinCap.Native;

sealed class PricesPusherClient : BaseLogReceiver
{
	private readonly WebSocketClient _client;

	public PricesPusherClient(string endpoint, IEnumerable<string> assets, SecureString token, int attemptsCount, WorkingTime workingTime)
	{
		// CoinCap requires a key in the socket URL. Never forward raw transport logs.
		_client = new(
			BuildAddress(endpoint, assets, token),
			(state, _) =>
			{
				this.AddInfoLog("{0}", state);
				return default;
			},
			(error, ct) => Error?.Invoke(SafeError(error), ct) ?? default,
			OnProcess,
			static (_, _) => { },
			static (_, _) => { },
			static (_, _) => { })
		{
			ReconnectAttempts = attemptsCount,
			WorkingTime = workingTime ?? throw new ArgumentNullException(nameof(workingTime)),
		};
	}

	public override string Name => nameof(CoinCap) + "_" + nameof(PricesPusherClient);

	public event Func<Exception, CancellationToken, ValueTask> Error;
	public event Func<IDictionary<string, decimal>, CancellationToken, ValueTask> PricesChanged;

	internal static string BuildAddress(string endpoint, IEnumerable<string> assets, SecureString token)
	{
		if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var address) || address.Scheme != "wss" ||
			address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
			throw new ArgumentException(LocalizedStrings.InvalidValue, nameof(endpoint));

		if (token.IsEmpty())
			throw new InvalidOperationException(LocalizedStrings.TokenNotSpecified);

		var names = string.Join(",", assets.Select(Uri.EscapeDataString));
		return $"{address.AbsoluteUri.TrimEnd('/')}/prices?assets={names}&apiKey={Uri.EscapeDataString(token.UnSecure())}";
	}

	private static Exception SafeError(Exception error)
		=> new InvalidOperationException($"{LocalizedStrings.ConnectionNotOk} ({error.GetType().Name})");

	protected override void DisposeManaged()
	{
		_client.Dispose();
		base.DisposeManaged();
	}

	public async ValueTask ConnectAsync(CancellationToken cancellationToken)
	{
		try
		{
			await _client.ConnectAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			throw SafeError(ex);
		}
	}

	public async ValueTask DisconnectAsync(CancellationToken cancellationToken)
	{
		try
		{
			await _client.DisconnectAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			throw SafeError(ex);
		}
	}

	internal static IDictionary<string, decimal> ParsePrices(string json)
	{
		var data = JObject.Parse(json);

		if (data["error"] != null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		return data.ToObject<Dictionary<string, decimal>>();
	}

	private ValueTask OnProcess(WebSocketMessage msg, CancellationToken cancellationToken)
		=> PricesChanged?.Invoke(ParsePrices(msg.AsString()), cancellationToken) ?? default;
}
