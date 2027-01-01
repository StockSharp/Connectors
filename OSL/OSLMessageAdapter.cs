namespace StockSharp.OSL;

/// <summary>
/// Spot market data and order entry for OSL Hong Kong.
/// </summary>
[MediaIcon(Media.MediaNames.osl)]
[Doc("topics/api/connectors/crypto_exchanges/osl.html")]
[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.OSLKey,
	Description = LocalizedStrings.CryptoConnectorKey, GroupName = LocalizedStrings.CryptocurrencyKey)]
[MessageAdapterCategory(MessageAdapterCategories.Crypto | MessageAdapterCategories.RealTime |
	MessageAdapterCategories.Ticks | MessageAdapterCategories.MarketDepth | MessageAdapterCategories.Level1 |
	MessageAdapterCategories.Candles | MessageAdapterCategories.History | MessageAdapterCategories.Transactions)]
public partial class OSLMessageAdapter : MessageAdapter, IKeySecretAdapter, IValidatableObject
{
	private const string _keySetting = "ProTradeKey";
	private const string _secretSetting = "ProTradeSecret";

	private readonly RestClient _client;
	private readonly ConcurrentDictionary<long, Func<CancellationToken, ValueTask>> _subscriptions = new();
	private readonly ConcurrentDictionary<long, (string Symbol, long OrderId)> _orders = new();
	private readonly ConcurrentDictionary<long, long> _transactions = new();
	private Dictionary<string, Instrument> _symbols;
	private int _polling;

	/// <summary>
	/// Initializes an OSL Hong Kong connection.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction identifier generator.</param>
	public OSLMessageAdapter(IdGenerator transactionIdGenerator)
		: this(transactionIdGenerator, null)
	{
	}

	internal OSLMessageAdapter(IdGenerator transactionIdGenerator, HttpMessageHandler handler)
		: base(transactionIdGenerator)
	{
		_client = new(handler);
		HeartbeatInterval = TimeSpan.FromSeconds(2);
		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);
		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <summary>Supported candle time frames.</summary>
	public static IEnumerable<TimeSpan> AllTimeFrames => _intervals.Keys;

	/// <inheritdoc />
	[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.KeyKey, GroupName = LocalizedStrings.ConnectionKey, Order = 0)]
	[BasicSetting]
	public SecureString Key { get; set; }

	/// <inheritdoc />
	[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.SecretKey,
		Description = LocalizedStrings.SecretDescKey, GroupName = LocalizedStrings.ConnectionKey, Order = 1)]
	[BasicSetting]
	public SecureString Secret { get; set; }

	/// <summary>
	/// Select the professional investor instrument list. This does not grant API permissions.
	/// </summary>
	[Display(Name = "PI", GroupName = "OSL", Order = 2)]
	[BasicSetting]
	public bool IsProfessional { get; set; }

	/// <inheritdoc />
	public override bool IsSupportTransactionLog => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.OSL];

	/// <inheritdoc />
	protected override bool ValidateSecurityId(SecurityId securityId)
		=> securityId.BoardCode.IsEmpty() || securityId.BoardCode.EqualsIgnoreCase(BoardCodes.OSL) || securityId.IsAssociated(BoardCodes.OSL);

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions ||
			dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override async Task SaveAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.SaveAsync(storage, cancellationToken);
		storage.Set(_keySetting, Key).Set(_secretSetting, Secret).Set(nameof(IsProfessional), IsProfessional);
	}

	/// <inheritdoc />
	public override async Task LoadAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.LoadAsync(storage, cancellationToken);
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		// Global credentials must never be sent to the Hong Kong API.
		Key = storage.GetValue<SecureString>(_keySetting);
		Secret = storage.GetValue<SecureString>(_secretSetting);
		IsProfessional = storage.GetValue<bool>(nameof(IsProfessional));
	}

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> !Key.IsEmpty() || !Secret.IsEmpty() ? this.ValidateRequired(a => a.Key, a => a.Secret) : [];

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_symbols != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		await SendOutConnectionStateAsync(ConnectionStates.Connecting, cancellationToken);
		try
		{
			var instruments = await _client.GetAsync<Instrument[]>("/api/v5/symbols", cancellationToken);
			_symbols = instruments
				.Where(s => s.Status == SymbolStatuses.Enabled && (IsProfessional ? s.IsPiAvailable : s.IsRetailAvailable))
				.ToDictionary(s => s.Symbol, StringComparer.OrdinalIgnoreCase);
			connectMsg.SessionId = Key.IsEmpty() ? "OSL public" : Portfolio;
			await SendOutConnectionStateAsync(ConnectionStates.Connected, cancellationToken);
		}
		catch
		{
			Clear();
			await SendOutConnectionStateAsync(ConnectionStates.Disconnected, cancellationToken);
			throw;
		}
	}

	private void Clear()
	{
		_symbols = null;
		_subscriptions.Clear();
		_orders.Clear();
		_transactions.Clear();
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		Clear();
		await SendOutConnectionStateAsync(ConnectionStates.Disconnected, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		Clear();
		await base.ResetAsync(resetMsg, cancellationToken);
	}

	private static SecurityId ToSecurityId(string code) => new() { BoardCode = BoardCodes.OSL, SecurityCode = code };

	private Dictionary<string, Instrument> Symbols => _symbols ?? throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

	private string Symbol(SecurityId id)
	{
		if (!ValidateSecurityId(id) || id.SecurityCode.IsEmpty() || !Symbols.TryGetValue(id.SecurityCode, out var item))
			throw new ArgumentException($"Instrument {id} is not available on OSL HK.", nameof(id));

		return item.Symbol;
	}

	private async ValueTask SubscribeAsync(ISubscriptionMessage request, Func<CancellationToken, ValueTask> poll, CancellationToken token)
	{
		if (!request.IsSubscribe)
		{
			_subscriptions.TryRemove(request.OriginalTransactionId, out _);
			await SendSubscriptionReplyAsync(request.TransactionId, token);
			return;
		}

		await SendSubscriptionReplyAsync(request.TransactionId, token);
		if (request.Count is not <= 0)
			await poll(token);

		if (!request.IsHistoryOnly())
			_subscriptions[request.TransactionId] = poll;

		await SendSubscriptionResultAsync(request, token);
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (Interlocked.Exchange(ref _polling, 1) != 0)
			return;

		try
		{
			foreach (var pair in _subscriptions)
			{
				try
				{
					await pair.Value(cancellationToken);
				}
				catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
				{
					await SendOutErrorAsync(ex, cancellationToken);
				}
			}
		}
		finally
		{
			Volatile.Write(ref _polling, 0);
		}
	}

	/// <inheritdoc />
	protected override void DisposeManaged()
	{
		Clear();
		_client.Dispose();
		base.DisposeManaged();
	}
}
