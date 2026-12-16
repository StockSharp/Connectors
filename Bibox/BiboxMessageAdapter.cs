namespace StockSharp.Bibox;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

[OrderCondition(typeof(BiboxOrderCondition))]
public partial class BiboxMessageAdapter : IValidatableObject
{
	private HttpClient _httpClient;
	private PusherClient _pusherClient;
	private Authenticator _authenticator;

	/// <summary>
	/// Initializes a new instance of the <see cref="BiboxMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public BiboxMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(10);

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
	public override string[] AssociatedBoards => [BoardCodes.Bibox];

	/// <inheritdoc />
	public override IEnumerable<int> SupportedOrderBookDepths => [5, 10, 20, 50, 100, 200, 500, 1000];

	private void SubscribePusherClient()
	{
		_pusherClient.StateChanged += SendOutConnectionStateAsync;
		_pusherClient.Error += SendOutErrorAsync;
		_pusherClient.PingReceived += SessionOnPingReceived;
		_pusherClient.TickerChanged += SessionOnTickerChanged;
		_pusherClient.NewTrades += SessionOnNewTrades;
		_pusherClient.NewCandles += SessionOnNewCandles;
		_pusherClient.OrderBookChanged += SessionOnOrderBookChanged;
		_pusherClient.OrderChanged += SessionOnOrderChanged;
		_pusherClient.BalancesChanged += SessionOnBalancesChanged;
	}

	private void UnsubscribePusherClient()
	{
		_pusherClient.StateChanged -= SendOutConnectionStateAsync;
		_pusherClient.Error -= SendOutErrorAsync;
		_pusherClient.PingReceived -= SessionOnPingReceived;
		_pusherClient.TickerChanged -= SessionOnTickerChanged;
		_pusherClient.NewTrades -= SessionOnNewTrades;
		_pusherClient.NewCandles -= SessionOnNewCandles;
		_pusherClient.OrderBookChanged -= SessionOnOrderBookChanged;
		_pusherClient.OrderChanged -= SessionOnOrderChanged;
		_pusherClient.BalancesChanged -= SessionOnBalancesChanged;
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

		if (_authenticator != null)
		{
			try
			{
				_authenticator.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			_authenticator = null;
		}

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

		_authenticator = new Authenticator(this.IsTransactional(), Key, Secret);

		_httpClient = new(RestEndpoint, _authenticator) { Parent = this };
		_pusherClient = new(WebSocketEndpoint, _authenticator, ReConnectionSettings.WorkingTime) { Parent = this };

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

	/// <inheritdoc />
	protected override ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		if (_pusherClient is PusherClient pc)
			return pc.ProcessPing(cancellationToken);

		return default;
	}

	private ValueTask SessionOnPingReceived(string id, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new TimeMessage
		{
			TransactionId = TransactionIdGenerator.GetNextId(),
			OriginalTransactionId = id,
			BackMode = MessageBackModes.Direct,
		}, cancellationToken);
	}
}
