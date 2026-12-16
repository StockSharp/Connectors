namespace StockSharp.Bitfinex;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

[OrderCondition(typeof(BitfinexOrderCondition))]
public partial class BitfinexMessageAdapter : IValidatableObject
{
	private HttpClient _httpClient;
	private PusherClient _pusherClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="BitfinexMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public BitfinexMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		//HeartbeatInterval = TimeSpan.FromSeconds(1);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.OrderLog);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override IEnumerable<int> SupportedOrderBookDepths => [25, 100];

	/// <inheritdoc />
	public override bool IsSupportOrderBookIncrements => true;

	/// <inheritdoc />
	public override bool IsSupportCandlesUpdates(MarketDataMessage subscription) => true;

	/// <inheritdoc />
	public override bool IsReplaceCommandEditCurrent => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.Bitfinex];

	private void SubscribePusherClient()
	{
		_pusherClient.StateChanged += SendOutConnectionStateAsync;
		_pusherClient.Error += SendOutErrorAsync;
		_pusherClient.OrderBookSnaphot += SessionOnOrderBookSnaphot;
		_pusherClient.OrderBookIncrement += SessionOnOrderBookIncrement;
		_pusherClient.NewTrade += SessionOnNewTrade;
		_pusherClient.NewOrderLog += SessionOnNewOrderLog;
		_pusherClient.TickerChanged += SessionOnTickerChanged;
		_pusherClient.NewCandle += SessionOnNewCandle;
		_pusherClient.OrderChanged += SessionOnOrderChanged;
		_pusherClient.OrderError += SessionOnOrderError;
		_pusherClient.NewOwnTrade += SessionOnNewOwnTrade;
		_pusherClient.NewWallet += SessionOnNewWallet;
		_pusherClient.NewPosition += SessionOnNewPosition;
	}

	private void UnsubscribePusherClient()
	{
		_pusherClient.StateChanged -= SendOutConnectionStateAsync;
		_pusherClient.Error -= SendOutErrorAsync;
		_pusherClient.OrderBookSnaphot -= SessionOnOrderBookSnaphot;
		_pusherClient.OrderBookIncrement -= SessionOnOrderBookIncrement;
		_pusherClient.NewTrade -= SessionOnNewTrade;
		_pusherClient.NewOrderLog -= SessionOnNewOrderLog;
		_pusherClient.TickerChanged -= SessionOnTickerChanged;
		_pusherClient.NewCandle -= SessionOnNewCandle;
		_pusherClient.OrderChanged -= SessionOnOrderChanged;
		_pusherClient.OrderError -= SessionOnOrderError;
		_pusherClient.NewOwnTrade -= SessionOnNewOwnTrade;
		_pusherClient.NewWallet -= SessionOnNewWallet;
		_pusherClient.NewPosition -= SessionOnNewPosition;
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

		if (_pusherClient != null)
		{
			try
			{
				UnsubscribePusherClient();
				await _pusherClient.DisconnectAsync(cancellationToken);
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_pusherClient = null;
		}

		_orderStatusId = 0;
		_candlesTransactions.Clear();

		await base.ResetAsync(resetMsg, cancellationToken);
	}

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

		if (_pusherClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		_httpClient = new(RestEndpoint, Key, Secret) { Parent = this };
		_pusherClient = new(PrivateWebSocketEndpoint, PublicWebSocketEndpoint, Key, Secret, ReConnectionSettings.ReAttemptCount, ReConnectionSettings.WorkingTime) { Parent = this };

		SubscribePusherClient();

		await _pusherClient.Connect(cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		if (_pusherClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		_httpClient.Dispose();
		_httpClient = null;

		await _pusherClient.DisconnectAsync(cancellationToken);
	}
}
