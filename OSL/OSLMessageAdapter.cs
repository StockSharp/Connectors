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
	private readonly Func<ISocketTransport> _createSocket;
	private SocketClient _publicStream;
	private SocketClient _privateStream;
	private readonly ConcurrentDictionary<long, Func<CancellationToken, ValueTask>> _candles = new();
	private readonly ConcurrentDictionary<long, (string Symbol, long OrderId)> _orders = new();
	private readonly ConcurrentDictionary<long, long> _transactions = new();
	private readonly ConcurrentDictionary<(string Symbol, string ClientId), TaskCompletionSource> _pendingOrders = new();
	private Dictionary<string, Instrument> _symbols;
	private int _polling;

	/// <summary>
	/// Initializes an OSL Hong Kong connection.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction identifier generator.</param>
	public OSLMessageAdapter(IdGenerator transactionIdGenerator)
		: this(transactionIdGenerator, null, null)
	{
	}

	internal OSLMessageAdapter(IdGenerator transactionIdGenerator, HttpMessageHandler handler, Func<ISocketTransport> createSocket)
		: base(transactionIdGenerator)
	{
		_client = new(handler);
		_createSocket = createSocket;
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
	public override IEnumerable<int> SupportedOrderBookDepths => [5, 15];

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
			_publicStream = new(_createSocket, (ex, ct) => SendOutErrorAsync(ex, ct), null, null);
			if (!Key.IsEmpty())
				_privateStream = new(_createSocket, (ex, ct) => SendOutErrorAsync(ex, ct), Key, Secret);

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
		_publicStream?.Dispose();
		_publicStream = null;
		_privateStream?.Dispose();
		_privateStream = null;
		_symbols = null;
		_candles.Clear();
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

	private async ValueTask SubscribeAsync(ISubscriptionMessage request, SocketClient stream,
		Func<StreamChannel[]> channels, Func<CancellationToken, ValueTask> snapshot,
		Func<StreamChannel, JArray, CancellationToken, ValueTask> process, CancellationToken token)
	{
		if (!request.IsSubscribe)
		{
			if (channels == null)
				_candles.TryRemove(request.OriginalTransactionId, out _);
			else if (stream != null)
				await stream.UnsubscribeAsync(request.OriginalTransactionId, token);

			await SendSubscriptionReplyAsync(request.TransactionId, token);
			return;
		}

		var history = request.IsHistoryOnly();
		if (history || channels == null)
		{
			await SendSubscriptionReplyAsync(request.TransactionId, token);
			if (request.Count is not <= 0)
				await snapshot(token);

			if (!history)
				_candles[request.TransactionId] = snapshot;
		}
		else
		{
			var args = channels();
			if (stream == null)
				throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

			var acknowledged = false;
			await stream.SubscribeAsync(request.TransactionId, args, async ct =>
			{
				if (!acknowledged)
				{
					await SendSubscriptionReplyAsync(request.TransactionId, ct);
					acknowledged = true;
				}

				if (snapshot != null)
					await snapshot(ct);
			}, process, token);
		}

		await SendSubscriptionResultAsync(request, token);
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (Interlocked.Exchange(ref _polling, 1) != 0)
			return;

		try
		{
			async ValueTask RunAsync(Func<CancellationToken, ValueTask> action)
			{
				try
				{
					await action(cancellationToken);
				}
				catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
				{
					await SendOutErrorAsync(ex, cancellationToken);
				}
			}

			if (_publicStream is { } publicStream)
				await RunAsync(publicStream.HeartbeatAsync);
			if (_privateStream is { } privateStream)
				await RunAsync(privateStream.HeartbeatAsync);
			foreach (var pair in _candles)
				await RunAsync(pair.Value);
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
