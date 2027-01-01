namespace StockSharp.RobinhoodCrypto;

/// <summary>Robinhood Crypto Trading API v2 for US crypto accounts.</summary>
[MediaIcon(Media.MediaNames.robinhood)]
[Doc("topics/api/connectors/stock_market/robinhood.html")]
[Display(
	ResourceType = typeof(RobinhoodCryptoDisplay),
	Name = nameof(RobinhoodCryptoDisplay.Name),
	Description = nameof(RobinhoodCryptoDisplay.Description),
	GroupName = nameof(RobinhoodCryptoDisplay.GroupName))]
[MessageAdapterCategory(MessageAdapterCategories.US | MessageAdapterCategories.Crypto |
	MessageAdapterCategories.RealTime | MessageAdapterCategories.Level1 | MessageAdapterCategories.Transactions)]
public sealed partial class RobinhoodCryptoMessageAdapter : MessageAdapter, IKeySecretAdapter, IValidatableObject
{
	/// <summary>Board for Robinhood Crypto trading pairs.</summary>
	public const string BoardCode = "ROBINHOODCRYPTO";

	private readonly HttpMessageHandler _handler;
	private readonly ConcurrentDictionary<long, Func<CancellationToken, ValueTask>> _subscriptions = new();
	private readonly ConcurrentDictionary<long, Guid> _clientIds = new();
	private readonly ConcurrentDictionary<Guid, long> _transactions = new();
	private readonly ConcurrentDictionary<Guid, (string Account, string Symbol, Guid ClientId)> _orders = new();
	private RestClient _client;
	private Dictionary<string, TradingPair> _pairs;
	private int _polling;

	/// <summary>Creates a Robinhood Crypto connection.</summary>
	/// <param name="transactionIdGenerator">Transaction identifier generator.</param>
	public RobinhoodCryptoMessageAdapter(IdGenerator transactionIdGenerator)
		: this(transactionIdGenerator, null)
	{
	}

	internal RobinhoodCryptoMessageAdapter(IdGenerator transactionIdGenerator, HttpMessageHandler handler)
		: base(transactionIdGenerator)
	{
		_handler = handler;
		HeartbeatInterval = TimeSpan.FromSeconds(5);
		this.AddMarketDataSupport();
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);
	}

	/// <inheritdoc />
	[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.KeyKey, GroupName = LocalizedStrings.ConnectionKey, Order = 0)]
	[BasicSetting]
	public SecureString Key { get; set; }

	/// <inheritdoc />
	[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.SecretKey,
		Description = LocalizedStrings.SecretDescKey, GroupName = LocalizedStrings.ConnectionKey, Order = 1)]
	[BasicSetting]
	public SecureString Secret { get; set; }

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCode];

	/// <inheritdoc />
	public override bool IsSupportTransactionLog => true;

	private RestClient Client => _client ?? throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges;

	/// <inheritdoc />
	public override async Task SaveAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.SaveAsync(storage, cancellationToken);
		storage.Set(nameof(Key), Key).Set(nameof(Secret), Secret);
	}

	/// <inheritdoc />
	public override async Task LoadAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.LoadAsync(storage, cancellationToken);
		Key = storage.GetValue<SecureString>(nameof(Key));
		Secret = storage.GetValue<SecureString>(nameof(Secret));
	}

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(a => a.Key, a => a.Secret);

	/// <inheritdoc />
	protected override bool ValidateSecurityId(SecurityId securityId)
		=> securityId.BoardCode.IsEmpty() || securityId.BoardCode.EqualsIgnoreCase(BoardCode) || securityId.IsAssociated(BoardCode);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_client != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		var client = new RestClient(Key, Secret, _handler);
		try
		{
			var pairs = await client.GetAsync<TradingPair>("trading/trading_pairs/", cancellationToken);
			_pairs = pairs.ToDictionary(p => p.Symbol, StringComparer.OrdinalIgnoreCase);
			_client = client;
			await base.ConnectAsync(connectMsg, cancellationToken);
		}
		catch
		{
			client.Dispose();
			_client = null;
			_pairs = null;
			throw;
		}
	}

	/// <inheritdoc />
	protected override ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		Clear();
		return base.DisconnectAsync(disconnectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		Clear();
		return base.ResetAsync(resetMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override void DisposeManaged()
	{
		Clear();
		_handler?.Dispose();
		base.DisposeManaged();
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (Interlocked.Exchange(ref _polling, 1) != 0)
			return;

		try
		{
			foreach (var subscription in _subscriptions)
			{
				try
				{
					await subscription.Value(cancellationToken);
				}
				catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
				{
					await SendOutErrorAsync(error, cancellationToken);
				}
			}
		}
		finally
		{
			Volatile.Write(ref _polling, 0);
		}
	}

	private void Clear()
	{
		_subscriptions.Clear();
		_orders.Clear();
		_transactions.Clear();
		_clientIds.Clear();
		_pairs = null;
		_client?.Dispose();
		_client = null;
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
}
