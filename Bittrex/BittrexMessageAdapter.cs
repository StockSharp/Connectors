namespace StockSharp.Bittrex;

public partial class BittrexMessageAdapter : IValidatableObject
{
	private HttpClient _httpClient;
	private PusherClient _pusherClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="BittrexMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public BittrexMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsSupportOrderBookIncrements => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.Bittrex];

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.IsTransactional()
			? this.ValidateRequired(a => a.SignalREndpoint, a => a.Key, a => a.Secret)
			: this.ValidateRequired(a => a.SignalREndpoint);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage msg, CancellationToken cancellationToken)
	{
		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		if (_httpClient != null || _pusherClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		var authenticator = new Authenticator(Key, Secret);
		_httpClient = new HttpClient(RestEndpoint, authenticator) { Parent = this };

		try
		{
			var client = _pusherClient = new PusherClient(SignalREndpoint);
			client.Error += SendOutErrorAsync;
			client.OrderBookChanged += SessionOnOrderBookChanged;
			client.NewTrade += SessionOnNewTrade;
			client.TickerChanged += SessionOnTickerChanged;
			client.BalanceChanged += SessionOnBalanceChanged;
			client.OrderChanged += SessionOnOrderChanged;
			client.Closed += async error =>
			{
				if (_pusherClient != client)
					return;

				await CloseSessionAsync();
				await SendOutDisconnectMessageAsync(error ?? new InvalidOperationException(LocalizedStrings.UnexpectedDisconnection), default);
			};

			await client.ConnectAsync(this.IsTransactional() ? authenticator : null, cancellationToken);
		}
		catch
		{
			await CloseSessionAsync();
			throw;
		}

		await SendOutMessageAsync(new ConnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage msg, CancellationToken cancellationToken)
	{
		if (_pusherClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		await CloseSessionAsync();
		await SendOutDisconnectMessageAsync(true, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage msg, CancellationToken cancellationToken)
	{
		await CloseSessionAsync();
		await SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	private async ValueTask CloseSessionAsync()
	{
		var client = Interlocked.Exchange(ref _pusherClient, null);
		var http = Interlocked.Exchange(ref _httpClient, null);

		try
		{
			if (client != null)
				await client.DisposeAsync();
		}
		finally
		{
			http?.Dispose();
			_orderInfo.Clear();
			_wsTradesSubscriptions.Clear();
			_wsBookSubscriptions.Clear();
			_wsSubscriptions.Clear();
			_summarySubscribed = false;
		}
	}

	/// <inheritdoc />
	protected override void DisposeManaged()
	{
		if (_pusherClient != null || _httpClient != null)
			AsyncHelper.Run(CloseSessionAsync);

		base.DisposeManaged();
	}
}
