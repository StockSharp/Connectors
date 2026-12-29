namespace StockSharp.CoinGecko;

public partial class CoinGeckoMessageAdapter
{
	private CoinGeckoApiTiers _tier = CoinGeckoApiTiers.Demo;
	private string _apiEndpoint = CoinGeckoApiTiers.Demo.GetApiEndpoint();

	/// <summary>CoinGecko API tier.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.ApiTierKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 0)]
	[BasicSetting]
	public CoinGeckoApiTiers Tier
	{
		get => _tier;
		set
		{
			var previousEndpoint = _tier.GetApiEndpoint();
			if (_apiEndpoint.EqualsIgnoreCase(previousEndpoint))
				_apiEndpoint = value.GetApiEndpoint();
			_tier = value;
		}
	}

	/// <inheritdoc />
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.TokenKey,
		Description = LocalizedStrings.TokenKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 1)]
	[BasicSetting]
	public SecureString Token { get; set; }

	/// <summary>CoinGecko REST API root ending in /api/v3.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.RestEndpointKey,
		GroupName = LocalizedStrings.AddressesKey,
		Order = 2)]
	[BasicSetting]
	public string ApiEndpoint
	{
		get => _apiEndpoint;
		set => _apiEndpoint = value;
	}

	/// <summary>CoinGecko Pro WebSocket endpoint.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.WebSocketEndpointKey,
		GroupName = LocalizedStrings.AddressesKey,
		Order = 3)]
	[BasicSetting]
	public string SocketEndpoint { get; set; } = "wss://stream.coingecko.com/v1";

	/// <summary>Default quote currency for aggregated coins.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.QuoteCurrencyKey,
		Description = LocalizedStrings.CoinGeckoSupportedQuoteCurrencyIdDescKey,
		GroupName = LocalizedStrings.MarketDataKey,
		Order = 0)]
	[BasicSetting]
	public string QuoteCurrency { get; set; } = "usd";

	/// <summary>Optional GeckoTerminal network filter for pool lookup.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.OnChainNetworkKey,
		Description = LocalizedStrings.OptionalGeckoTerminalNetworkIdUsedForPoolSearchDescKey,
		GroupName = LocalizedStrings.MarketDataKey,
		Order = 1)]
	public string OnchainNetwork { get; set; }

	/// <summary>Use the paid CoinGecko WebSocket for live subscriptions.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.StreamingKey,
		Description = LocalizedStrings.UseCoinGeckoProWebSocketAnalystPlanOrAboveDescKey,
		GroupName = LocalizedStrings.MarketDataKey,
		Order = 2)]
	[BasicSetting]
	public bool IsStreamingEnabled { get; set; } = true;

	private TimeSpan _requestInterval = TimeSpan.FromSeconds(2);

	/// <summary>Minimum delay between REST requests.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.IntervalKey,
		Description = LocalizedStrings.IntervalKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 4)]
	public TimeSpan RequestInterval
	{
		get => _requestInterval;
		set => _requestInterval = value >= TimeSpan.Zero &&
			value <= TimeSpan.FromMinutes(1)
				? value
				: throw new ArgumentOutOfRangeException(nameof(value), value,
					"Request interval must be between zero and one minute.");
	}

	private int _maximumItems = 25000;

	/// <summary>Maximum number of securities returned by a lookup.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.MaximumItemsKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 5)]
	public int MaximumItems
	{
		get => _maximumItems;
		set => _maximumItems = value is >= 1 and <= 100000
			? value
			: throw new ArgumentOutOfRangeException(nameof(value), value,
				"Maximum item count must be between one and 100000.");
	}

	private int _poolSearchPages = 3;

	/// <summary>Maximum number of 20-item on-chain search pages.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.PoolSearchPagesKey,
		GroupName = LocalizedStrings.ConnectionKey,
		Order = 6)]
	public int PoolSearchPages
	{
		get => _poolSearchPages;
		set => _poolSearchPages = value is >= 1 and <= 10
			? value
			: throw new ArgumentOutOfRangeException(nameof(value), value,
				"Pool search pages must be between one and ten.");
	}

	private int _historyLimit = 10000;

	/// <summary>Maximum history items per subscription.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.CountKey,
		Description = LocalizedStrings.CountKey,
		GroupName = LocalizedStrings.HistoryKey,
		Order = 0)]
	public int HistoryLimit
	{
		get => _historyLimit;
		set => _historyLimit = value is >= 1 and <= 100000
			? value
			: throw new ArgumentOutOfRangeException(nameof(value), value,
				"History limit must be between one and 100000.");
	}

	/// <inheritdoc />
	public override async Task SaveAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.SaveAsync(storage, cancellationToken);
		storage
			.Set(nameof(Tier), Tier)
			.Set(nameof(Token), Token)
			.Set(nameof(ApiEndpoint), ApiEndpoint)
			.Set(nameof(SocketEndpoint), SocketEndpoint)
			.Set(nameof(QuoteCurrency), QuoteCurrency)
			.Set(nameof(OnchainNetwork), OnchainNetwork)
			.Set(nameof(IsStreamingEnabled), IsStreamingEnabled)
			.Set(nameof(RequestInterval), RequestInterval)
			.Set(nameof(MaximumItems), MaximumItems)
			.Set(nameof(PoolSearchPages), PoolSearchPages)
			.Set(nameof(HistoryLimit), HistoryLimit);
	}

	/// <inheritdoc />
	public override async Task LoadAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.LoadAsync(storage, cancellationToken);
		// Profiles saved with a heartbeat would send unsupported TimeMessage requests.
		HeartbeatInterval = TimeSpan.Zero;
		Tier = storage.GetValue(nameof(Tier), Tier);
		Token = storage.GetValue<SecureString>(nameof(Token));
		ApiEndpoint = storage.GetValue(nameof(ApiEndpoint), ApiEndpoint);
		SocketEndpoint = storage.GetValue(nameof(SocketEndpoint), SocketEndpoint);
		QuoteCurrency = storage.GetValue(nameof(QuoteCurrency), QuoteCurrency);
		OnchainNetwork = storage.GetValue<string>(nameof(OnchainNetwork));
		IsStreamingEnabled = storage.GetValue(nameof(IsStreamingEnabled),
			IsStreamingEnabled);
		RequestInterval = storage.GetValue(nameof(RequestInterval), RequestInterval);
		MaximumItems = storage.GetValue(nameof(MaximumItems), MaximumItems);
		PoolSearchPages = storage.GetValue(nameof(PoolSearchPages), PoolSearchPages);
		HistoryLimit = storage.GetValue(nameof(HistoryLimit), HistoryLimit);
	}

	/// <inheritdoc />
	public override ValueTask<IMessageAdapter> CloneAsync(CancellationToken cancellationToken)
		=> new(new CoinGeckoMessageAdapter(TransactionIdGenerator)
		{
			Tier = Tier,
			Token = Token,
			ApiEndpoint = ApiEndpoint,
			SocketEndpoint = SocketEndpoint,
			QuoteCurrency = QuoteCurrency,
			OnchainNetwork = OnchainNetwork,
			IsStreamingEnabled = IsStreamingEnabled,
			RequestInterval = RequestInterval,
			MaximumItems = MaximumItems,
			PoolSearchPages = PoolSearchPages,
			HistoryLimit = HistoryLimit,
		});

	/// <inheritdoc />
	public override string ToString() => base.ToString() + $": {Tier}";
}
