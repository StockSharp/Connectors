namespace StockSharp.AngelOne;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

public partial class AngelOneMessageAdapter : IValidatableObject
{
	private AngelOneRestClient _restClient;
	private AngelOneMarketDataClient _marketClient;
	private AngelOneOrderClient _orderClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="AngelOneMessageAdapter"/>.
	/// </summary>
	public AngelOneMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(10);
		ReConnectionSettings.TimeOutInterval = TimeSpan.FromMinutes(2);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsReplaceCommandEditCurrent => true;

	/// <inheritdoc />
	public override bool IsSupportTransactionLog => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards { get; } = ["NSE", "NFO", "BSE", "BFO", "MCX", "NCDEX", "NCO", "CDS"];

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(
			a => a.Login, a => a.Password, a => a.ApiKey, a => a.TotpSecret, a => a.ClientLocalIp,
			a => a.ClientPublicIp, a => a.MacAddress, a => a.RestEndpoint, a => a.InstrumentEndpoint,
			this.IsMarketData() ? a => a.MarketWebSocketEndpoint : null,
			this.IsTransactional() ? a => a.OrderWebSocketEndpoint : null);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_restClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		_restClient = new(Login, Password, ApiKey, TotpSecret, ClientLocalIp, ClientPublicIp,
			MacAddress, RestEndpoint, InstrumentEndpoint) { Parent = this };
		await _restClient.Login(cancellationToken);

		if (this.IsMarketData())
		{
			_marketClient = new(_restClient.JwtToken, ApiKey.UnSecure(), Login, _restClient.FeedToken,
				ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime,
				MarketWebSocketEndpoint) { Parent = this };
			_marketClient.TickReceived += OnTickReceived;
			_marketClient.StateChanged += SendOutConnectionStateAsync;
			_marketClient.Error += SendOutErrorAsync;
			await _marketClient.Connect(cancellationToken);
		}

		if (this.IsTransactional())
		{
			_orderClient = new(_restClient.JwtToken, ApiKey.UnSecure(), Login, _restClient.FeedToken,
				ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime,
				OrderWebSocketEndpoint) { Parent = this };
			_orderClient.OrderReceived += OnOrderReceived;
			_orderClient.StateChanged += SendOutConnectionStateAsync;
			_orderClient.Error += SendOutErrorAsync;
			await _orderClient.Connect(cancellationToken);
		}

		await base.ConnectAsync(connectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_restClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		if (_marketClient != null)
			await _marketClient.DisconnectAsync(cancellationToken);

		if (_orderClient != null)
			await _orderClient.DisconnectAsync(cancellationToken);

		await _restClient.Logout(cancellationToken);
		await base.DisconnectAsync(disconnectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (_marketClient != null)
			await _marketClient.SendHeartbeat(cancellationToken);
		if (_orderClient != null)
			await _orderClient.SendHeartbeat(cancellationToken);
		if (_portfolioSubscriptionId != 0)
			await SendPortfolioSnapshot(cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		if (_marketClient != null)
		{
			_marketClient.TickReceived -= OnTickReceived;
			_marketClient.StateChanged -= SendOutConnectionStateAsync;
			_marketClient.Error -= SendOutErrorAsync;
			_marketClient.Dispose();
			_marketClient = null;
		}

		if (_orderClient != null)
		{
			_orderClient.OrderReceived -= OnOrderReceived;
			_orderClient.StateChanged -= SendOutConnectionStateAsync;
			_orderClient.Error -= SendOutErrorAsync;
			_orderClient.Dispose();
			_orderClient = null;
		}

		_restClient?.Dispose();
		_restClient = null;

		_marketSubscriptions.Clear();
		_securityIds.Clear();
		_lastTicks.Clear();
		_orderTransactions.Clear();
		_orderFills.Clear();
		_orderVarieties.Clear();
		_tradeIds.Clear();
		_orderStatusSubscriptionId = 0;
		_portfolioSubscriptionId = 0;
		_portfolioName = null;

		await base.ResetAsync(resetMsg, cancellationToken);
	}
}
