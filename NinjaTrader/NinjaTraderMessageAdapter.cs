namespace StockSharp.NinjaTrader;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

[OrderCondition(typeof(NinjaTraderOrderCondition))]
public partial class NinjaTraderMessageAdapter : IValidatableObject
{
	private NinjaTraderClient _httpClient;
	private NinjaTraderSocketClient _marketSocket;
	private NinjaTraderSocketClient _accountSocket;

	/// <summary>
	/// Initializes a new instance of the <see cref="NinjaTraderMessageAdapter"/>.
	/// </summary>
	public NinjaTraderMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(1);
		ReConnectionSettings.TimeOutInterval = TimeSpan.FromMinutes(2);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <summary>
	/// Supported time frames.
	/// </summary>
	public static IEnumerable<TimeSpan> AllTimeFrames =>
	[
		TimeSpan.FromMinutes(1),
		TimeSpan.FromMinutes(5),
		TimeSpan.FromMinutes(15),
		TimeSpan.FromMinutes(30),
		TimeSpan.FromHours(1),
		TimeSpan.FromDays(1),
	];

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsReplaceCommandEditCurrent => true;

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(
			a => a.Login, a => a.Password, a => a.Key, a => a.Secret, a => a.AppId, a => a.AppVersion,
			a => a.DeviceId,
			IsDemo ? a => a.DemoRestEndpoint : a => a.RestEndpoint,
			this.IsMarketData() ? (IsDemo ? a => a.DemoMarketWebSocketEndpoint : a => a.MarketWebSocketEndpoint) : null,
			this.IsTransactional() ? (IsDemo ? a => a.DemoAccountWebSocketEndpoint : a => a.AccountWebSocketEndpoint) : null);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient != null || _marketSocket != null || _accountSocket != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		try
		{
			await ConnectClientsAsync(cancellationToken);
		}
		catch
		{
			DisposeClients();
			throw;
		}

		await base.ConnectAsync(connectMsg, cancellationToken);
	}

	private async Task ConnectClientsAsync(CancellationToken cancellationToken)
	{
		var restEndpoint = IsDemo ? DemoRestEndpoint : RestEndpoint;
		_httpClient = new(restEndpoint, Login, Password, AppId, AppVersion, DeviceId, Key?.UnSecure(), Secret) { Parent = this };
		await _httpClient.Authenticate(this.IsMarketData(), cancellationToken);

		if (this.IsMarketData())
		{
			var endpoint = IsDemo ? DemoMarketWebSocketEndpoint : MarketWebSocketEndpoint;
			_marketSocket = new(endpoint, _httpClient.MarketDataAccessToken, ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime) { Parent = this };
			_marketSocket.QuoteReceived += OnQuoteReceived;
			_marketSocket.DomReceived += OnDomReceived;
			_marketSocket.ChartReceived += OnChartReceived;
			_marketSocket.Error += OnSocketError;
			_marketSocket.StateChanged += SendOutConnectionStateAsync;
			await _marketSocket.ConnectAsync(cancellationToken);
		}

		if (this.IsTransactional())
		{
			var endpoint = IsDemo ? DemoAccountWebSocketEndpoint : AccountWebSocketEndpoint;
			_accountSocket = new(endpoint, _httpClient.AccessToken, ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime) { Parent = this };
			_accountSocket.EntityReceived += OnEntityReceived;
			_accountSocket.Error += OnSocketError;
			_accountSocket.StateChanged += SendOutConnectionStateAsync;
			await _accountSocket.ConnectAsync(cancellationToken);
		}
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		if (_marketSocket != null)
			await _marketSocket.DisconnectAsync(cancellationToken);

		if (_accountSocket != null)
			await _accountSocket.DisconnectAsync(cancellationToken);

		DisposeClients();
		await base.DisconnectAsync(disconnectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		DisposeClients();
		await base.ResetAsync(resetMsg, cancellationToken);
	}

	private void DisposeClients()
	{
		if (_marketSocket != null)
		{
			_marketSocket.QuoteReceived -= OnQuoteReceived;
			_marketSocket.DomReceived -= OnDomReceived;
			_marketSocket.ChartReceived -= OnChartReceived;
			_marketSocket.Error -= OnSocketError;
			_marketSocket.StateChanged -= SendOutConnectionStateAsync;
			_marketSocket.Dispose();
			_marketSocket = null;
		}

		if (_accountSocket != null)
		{
			_accountSocket.EntityReceived -= OnEntityReceived;
			_accountSocket.Error -= OnSocketError;
			_accountSocket.StateChanged -= SendOutConnectionStateAsync;
			_accountSocket.Dispose();
			_accountSocket = null;
		}

		_httpClient?.Dispose();
		_httpClient = null;
		ClearState();
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (_marketSocket != null)
			await _marketSocket.SendHeartbeat(cancellationToken);
		if (_accountSocket != null)
			await _accountSocket.SendHeartbeat(cancellationToken);
	}

	private ValueTask OnSocketError(Exception error, CancellationToken cancellationToken)
		=> SendOutErrorAsync(error, cancellationToken);
}
