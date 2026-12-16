namespace StockSharp.GateIO;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;

public partial class GateIOMessageAdapter : IValidatableObject
{
	private Authenticator _authenticator;
	private readonly CachedSynchronizedDictionary<string, NativeAdapter> _adapters = new(StringComparer.InvariantCultureIgnoreCase);
	private ConnectionStateTracker _tracker;

	/// <summary>
	/// Initializes a new instance of the <see cref="GateIOMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public GateIOMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		HeartbeatInterval = TimeSpan.FromSeconds(10);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsSupportCandlesUpdates(MarketDataMessage subscription)
		=> true;

	/// <inheritdoc />
	public override bool IsSupportOrderBookIncrements => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards
		=> [BoardCodes.GateIO, BoardCodes.GateIODelivery, BoardCodes.GateIOPerpetual, BoardCodes.GateIOOptions];

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		foreach (var (_, adapter) in _adapters.CopyAndClear())
		{
			try
			{
				adapter.NewOutMessage -= SendOutMessageAsync;
				adapter.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}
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

		if (_tracker is not null)
		{
			_tracker.StateChanged -= SendOutConnectionStateAsync;
			_tracker.Dispose();
			_tracker = null;
		}

		await SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.IsTransactional()
			? this.ValidateRequired(a => a.Key, a => a.Secret)
			: [];

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg, CancellationToken cancellationToken)
	{
		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		if (_adapters.Count > 0)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		_authenticator = new(this.IsTransactional(), Key, Secret);

		_tracker = new();
		_tracker.StateChanged += SendOutConnectionStateAsync;

		void addAdapter(NativeAdapter adapter)
		{
			adapter.Parent = this;
			adapter.NewOutMessage += SendOutMessageAsync;
			_adapters.Add(adapter.BoardCode, adapter);
			_tracker.Add(adapter);
		}

		if (Sections.Contains(GateIOSections.Spot))
			addAdapter(new Native.Spot.SpotAdapter(this, _authenticator));

		if (Sections.Contains(GateIOSections.Perpetual))
			addAdapter(new Native.Futures.FuturesAdapter(this, _authenticator));

		if (Sections.Contains(GateIOSections.Delivery))
			addAdapter(new Native.Delivery.DeliveryAdapter(this, _authenticator));

		if (Sections.Contains(GateIOSections.Options))
			addAdapter(new Native.Options.OptionsAdapter(this, _authenticator));

		await _tracker.ConnectAsync(cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		if (_adapters.Count == 0)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		return _tracker.DisconnectAsync(cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
		=> _adapters.CachedValues.Select(a => a.Time(timeMsg, cancellationToken)).WhenAll();
}