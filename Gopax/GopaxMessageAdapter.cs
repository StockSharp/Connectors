namespace StockSharp.Gopax;

partial class GopaxMessageAdapter : IValidatableObject
{
	private readonly Uri _restEndpoint;
	private HttpClient _httpClient;
	private DateTime? _lastTimeBalanceCheck;

	/// <summary>
	/// Initializes a new instance of the <see cref="GopaxMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public GopaxMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(1);
		BalanceCheckInterval = TimeSpan.FromSeconds(3);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	internal GopaxMessageAdapter(IdGenerator transactionIdGenerator, Uri restEndpoint)
		: this(transactionIdGenerator)
	{
		_restEndpoint = restEndpoint ?? throw new ArgumentNullException(nameof(restEndpoint));
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.Gopax];

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.IsTransactional()
			? this.ValidateRequired(a => a.Key, a => a.Secret)
			: [];

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		var endpoint = _restEndpoint ?? new Uri($"https://api.{Address}");
		_httpClient = new HttpClient(Key, Secret, endpoint) { Parent = this };

		await SendOutMessageAsync(new ConnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		_httpClient.Dispose();
		_httpClient = null;

		return SendOutMessageAsync(new DisconnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		if (_httpClient != null)
		{
			try
			{
				_httpClient.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_httpClient = null;
		}

		_orderInfo.Clear();
		_orderIds.Clear();
		_ownTradesLatestId = null;
		_lastTimeBalanceCheck = null;

		_orderBookSubscriptions.Clear();
		_tradesSubscriptions.Clear();
		_level1Subscriptions.Clear();
		_candlesSubscriptions.Clear();

		await SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		// orders, balances and own trades are private, a market data only session has no
		// credentials for them and must not poll them
		if (this.IsTransactional())
		{
			if (_orderInfo.Count > 0)
			{
				await OrderStatusAsync(null, cancellationToken);
				await PortfolioLookupAsync(null, cancellationToken);
			}

			if (BalanceCheckInterval > TimeSpan.Zero &&
				(_lastTimeBalanceCheck == null || (CurrentTime - _lastTimeBalanceCheck) > BalanceCheckInterval))
			{
				await PortfolioLookupAsync(null, cancellationToken);
				await ProcessOwnTradesAsync(cancellationToken);
			}
		}

		await ProcessSubscriptionsAsync(cancellationToken);
	}
}