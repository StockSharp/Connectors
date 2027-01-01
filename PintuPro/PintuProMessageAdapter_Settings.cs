namespace StockSharp.PintuPro;

/// <summary>
/// The message adapter for Pintu Pro.
/// </summary>
[MediaIcon(Media.MediaNames.pintupro)]
[Doc("topics/api/connectors/crypto_exchanges/pintu_pro.html")]
[Display(
	ResourceType = typeof(LocalizedStrings),
	Name = LocalizedStrings.PintuProKey,
	Description = LocalizedStrings.CryptoConnectorKey,
	GroupName = LocalizedStrings.CryptocurrencyKey)]
[MessageAdapterCategory(MessageAdapterCategories.Crypto |
	MessageAdapterCategories.RealTime | MessageAdapterCategories.Free |
	MessageAdapterCategories.Ticks | MessageAdapterCategories.MarketDepth |
	MessageAdapterCategories.Level1 | MessageAdapterCategories.History |
	MessageAdapterCategories.Transactions)]
[OrderCondition(typeof(PintuProOrderCondition))]
public partial class PintuProMessageAdapter : MessageAdapter, IKeySecretAdapter, IDemoAdapter
{
	private const string _defaultRestEndpoint =
		"https://api.uat.pintupro.com";
	private const string _defaultWebSocketEndpoint =
		"wss://stream.uat.pintupro.com";
	private const string _productionRestEndpoint = "https://api.pintu.pro";
	private const string _productionWebSocketEndpoint = "wss://stream.pintu.pro";
	private bool _isDemo = true;

	/// <inheritdoc />
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.DemoKey,
		Description = LocalizedStrings.DemoModeKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 0)]
	[BasicSetting]
	public bool IsDemo
	{
		get => _isDemo;
		set
		{
			if (_isDemo == value)
				return;

			if (_restClient != null || _socketClient != null)
				throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

			_isDemo = value;
			Key = Secret = null;
			RestEndpoint = value ? _defaultRestEndpoint : _productionRestEndpoint;
			WebSocketEndpoint = value ? _defaultWebSocketEndpoint : _productionWebSocketEndpoint;
		}
	}

	/// <inheritdoc />
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.KeyKey,
		Description = LocalizedStrings.KeyKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 1)]
	[BasicSetting]
	public SecureString Key { get; set; }

	/// <inheritdoc />
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.SecretKey,
		Description = LocalizedStrings.SecretDescKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 2)]
	[BasicSetting]
	public SecureString Secret { get; set; }

	/// <summary>
	/// REST API endpoint.
	/// </summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.AddressKey,
		Description = LocalizedStrings.ServerAddressKey,
		GroupName = LocalizedStrings.AddressesKey,
		Order = 0)]
	[BasicSetting]
	public string RestEndpoint { get; set; } = _defaultRestEndpoint;

	/// <summary>
	/// WebSocket API endpoint.
	/// </summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.WebSocketKey,
		Description = LocalizedStrings.WsEndpointKey,
		GroupName = LocalizedStrings.WebSocketAddressesKey,
		Order = 0)]
	[BasicSetting]
	public string WebSocketEndpoint { get; set; } = _defaultWebSocketEndpoint;

	/// <inheritdoc />
	public override async Task SaveAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.SaveAsync(storage, cancellationToken);
		storage
			.Set(nameof(IsDemo), IsDemo)
			.Set(nameof(Key), Key)
			.Set(nameof(Secret), Secret)
			.Set(nameof(RestEndpoint), RestEndpoint)
			.Set(nameof(WebSocketEndpoint), WebSocketEndpoint);
	}

	/// <inheritdoc />
	public override async Task LoadAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.LoadAsync(storage, cancellationToken);
		IsDemo = storage.GetValue(nameof(IsDemo), true);
		Key = storage.GetValue<SecureString>(nameof(Key));
		Secret = storage.GetValue<SecureString>(nameof(Secret));
		RestEndpoint = NormalizeEndpoint(storage.GetValue<string>(nameof(RestEndpoint)),
			_defaultRestEndpoint, "https");
		WebSocketEndpoint = NormalizeEndpoint(storage.GetValue<string>(nameof(WebSocketEndpoint)),
			_defaultWebSocketEndpoint, "wss");
	}

	private string NormalizeEndpoint(string endpoint, string fallback, string scheme)
	{
		endpoint = endpoint?.Trim();
		if (endpoint.IsEmpty())
			return IsDemo ? fallback : null;

		if (!endpoint.Contains("://", StringComparison.Ordinal))
			endpoint = $"{scheme}://{endpoint.TrimStart('/')}";
		return endpoint.TrimEnd('/');
	}

	/// <inheritdoc />
	public override string ToString()
		=> base.ToString() + $": Key={Key.ToId()}";
}
