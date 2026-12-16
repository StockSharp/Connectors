namespace StockSharp.Kraken;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

[OrderCondition(typeof(KrakenOrderCondition))]
public partial class KrakenMessageAdapter : IValidatableObject
{
	private Native.Spot.SpotHttpClient _spotHttpClient;
	private Native.Spot.SpotPusherClient _spotPusherClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="KrakenMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public KrakenMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = DefaultHeartbeatInterval;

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
	public override IEnumerable<int> SupportedOrderBookDepths { get; } = [10, 25, 100, 500, 1000];

	/// <inheritdoc />
	public override bool IsSupportExecutionsPnL => true;

	/// <inheritdoc />
	public override bool IsSupportOrderBookIncrements => true;

	/// <inheritdoc />
	public override bool IsSupportCandlesUpdates(MarketDataMessage subscription) => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.Kraken];

	private void SubscribePusherClient()
	{
		_spotPusherClient.StateChanged += SendOutConnectionStateAsync;
		_spotPusherClient.Error += SendOutErrorAsync;
		_spotPusherClient.SubscriptionResponse += SessionOnSubscriptionResponse;
		_spotPusherClient.TickerChanged += SessionOnTickerChanged;
		_spotPusherClient.NewTrades += SessionOnNewTrades;
		_spotPusherClient.OrderBookChanged += SessionOnOrderBookChanged;
		_spotPusherClient.NewCandle += SessionOnNewCandle;
		_spotPusherClient.SystemUpdated += SessionOnSystemUpdated;
	}

	private void UnsubscribePusherClient()
	{
		_spotPusherClient.StateChanged -= SendOutConnectionStateAsync;
		_spotPusherClient.Error -= SendOutErrorAsync;
		_spotPusherClient.SubscriptionResponse -= SessionOnSubscriptionResponse;
		_spotPusherClient.TickerChanged -= SessionOnTickerChanged;
		_spotPusherClient.NewTrades -= SessionOnNewTrades;
		_spotPusherClient.OrderBookChanged -= SessionOnOrderBookChanged;
		_spotPusherClient.NewCandle -= SessionOnNewCandle;
		_spotPusherClient.SystemUpdated -= SessionOnSystemUpdated;
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		_orderInfo.Clear();

		if (_spotHttpClient != null)
		{
			try
			{
				_spotHttpClient.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_spotHttpClient = null;
		}

		if (_spotPusherClient != null)
		{
			try
			{
				UnsubscribePusherClient();
				await _spotPusherClient.DisconnectAsync(cancellationToken);
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_spotPusherClient = null;
		}

		_orderBooks.Clear();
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
		if (_spotHttpClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		_spotHttpClient = new(Key, Secret, RestEndpoint) { Parent = this };

		_spotPusherClient = new(WebSocketEndpoint, ReConnectionSettings.WorkingTime) { Parent = this };
		SubscribePusherClient();

		await _spotPusherClient.Connect(cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_spotHttpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		_spotHttpClient.Dispose();
		_spotHttpClient = null;

		await _spotPusherClient.DisconnectAsync(cancellationToken);
	}
}
