namespace StockSharp.Tradier;

using Ecng.Configuration;

[OrderCondition(typeof(TradierOrderCondition))]
public partial class TradierMessageAdapter : IOAuthAdapter
{
	private const long _socialId = 10;

	/// <inheritdoc />
	async Task IOAuthAdapter.AuthorizeAsync(IOAuthBrowser browser, CancellationToken cancellationToken)
	{
		await browser.AuthorizeAsync(_socialId, IsDemo, cancellationToken);
		// Connect through the approved provider instead of the manually entered credential.
		Token = null;
	}

	private HttpClient _httpClient;
	private MarketDataClient _mdClient;
	private AccountClient _accClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="TradierMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public TradierMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(1);

		ReConnectionSettings.TimeOutInterval = TimeSpan.FromMinutes(2);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsReplaceCommandEditCurrent => true;

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (_mdClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (_accClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		var token = Token;

		if (token.IsEmpty())
		{
			var provider = ConfigManager.GetService<IOAuthProvider>();

			var authToken = await provider.RequestToken(
				_socialId,
				IsDemo,
				cancellationToken);

			token = (authToken ?? throw new InvalidOperationException(LocalizedStrings.TokenNotSpecified)).Value.Secure();
		}

		_httpClient = new(IsDemo ? DemoRestEndpoint : RestEndpoint, token) { Parent = this };

		_mdClient = this.IsMarketData() ? new(
			IsDemo ? DemoMarketWebSocketEndpoint : MarketWebSocketEndpoint,
			(await _httpClient.CreateMarketStreaming(cancellationToken)).sessionId,
			ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime) { Parent = this } : null;
		_accClient = this.IsTransactional() ? new(
			IsDemo ? DemoAccountWebSocketEndpoint : AccountWebSocketEndpoint,
			(await _httpClient.CreateAccountStreaming(cancellationToken)).sessionId,
			ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime) { Parent = this } : null;

		if (_mdClient is MarketDataClient mdc)
		{
			mdc.QuoteReceived += SessionOnQuoteReceived;
			mdc.TradeReceived += SessionOnTradeReceived;
			mdc.SummaryReceived += SessionOnSummaryReceived;
			mdc.StateChanged += SendOutConnectionStateAsync;
			mdc.Error += SendOutErrorAsync;
		}

		if (_accClient is AccountClient ac)
		{
			ac.OrderReceived += SessionOnOrderReceived;
			ac.StateChanged += SendOutConnectionStateAsync;
			ac.Error += SendOutErrorAsync;
		}

		await _mdClient.Connect(cancellationToken);
		await _accClient.Connect(cancellationToken);

		await base.ConnectAsync(connectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		if (_mdClient != null)
			await _mdClient.DisconnectAsync(cancellationToken);

		if (_accClient != null)
			await _accClient.DisconnectAsync(cancellationToken);

		await base.DisconnectAsync(disconnectMsg, cancellationToken);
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

		if (_mdClient is MarketDataClient mdc)
		{
			try
			{
				mdc.QuoteReceived -= SessionOnQuoteReceived;
				mdc.TradeReceived -= SessionOnTradeReceived;
				mdc.SummaryReceived -= SessionOnSummaryReceived;
				mdc.StateChanged -= SendOutConnectionStateAsync;
				mdc.Error -= SendOutErrorAsync;

				mdc.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_mdClient = null;
		}

		if (_accClient is AccountClient ac)
		{
			try
			{
				ac.OrderReceived -= SessionOnOrderReceived;
				ac.StateChanged -= SendOutConnectionStateAsync;
				ac.Error -= SendOutErrorAsync;

				ac.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_accClient = null;
		}

		_mdTransIds.Clear();
		_orderBalances.Clear();

		await base.ResetAsync(resetMsg, cancellationToken);
	}
}
