namespace StockSharp.Exegy;

public partial class ExegyMessageAdapter : IValidatableObject
{
	private ExegyCatalog _catalog;
	private TimeZoneInfo _defaultTimeZone;

	/// <summary>Initializes a new instance.</summary>
	public ExegyMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		this.AddMarketDataSupport();
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.OrderLog);
	}

	/// <inheritdoc />
	public override string[] AssociatedBoards { get; } = [ExegyExtensions.BoardCode];

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities;

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(a => a.DataDirectory);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg,
		CancellationToken cancellationToken)
	{
		if (_catalog != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		_defaultTimeZone = ExegyExtensions.ResolveTimeZone(DefaultTimeZoneId);
		try
		{
			_catalog = ExegyCatalog.Load(DataDirectory, IsRecursive, cancellationToken);
			await base.ConnectAsync(connectMsg, cancellationToken);
		}
		catch
		{
			ClearState();
			throw;
		}
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg,
		CancellationToken cancellationToken)
	{
		if (_catalog == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);
		ClearState();
		await base.DisconnectAsync(disconnectMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg,
		CancellationToken cancellationToken)
	{
		ClearState();
		await base.ResetAsync(resetMsg, cancellationToken);
	}

	private ExegyCatalog SafeCatalog()
		=> _catalog ?? throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

	private void ClearState()
	{
		_catalog = null;
		_defaultTimeZone = null;
	}
}
