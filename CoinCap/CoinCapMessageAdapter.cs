namespace StockSharp.CoinCap;

public partial class CoinCapMessageAdapter
{
	private HttpClient _httpClient;

	/// <summary>
	/// Initializes a new instance of the <see cref="CoinCapMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public CoinCapMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		this.AddMarketDataSupport();
		this.RemoveTransactionalSupport();

		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);
	}

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override string[] AssociatedBoards { get; } = new[] { BoardCodes.CoinCap };

	/// <inheritdoc />
	protected override bool ValidateSecurityId(SecurityId secId)
		=> secId.IsAssociated(BoardCodes.CoinCap);

	/// <inheritdoc />
	protected override ValueTask ConnectAsync(ConnectMessage msg, CancellationToken cancellationToken)
	{
		if (Token.IsEmpty())
			throw new InvalidOperationException(LocalizedStrings.TokenNotSpecified);

		if (_httpClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		_httpClient = new HttpClient(Address, Token) { Parent = this };
		return SendOutMessageAsync(new ConnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage msg, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
			throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		await CloseSessionAsync(cancellationToken);
		await SendOutMessageAsync(new DisconnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage msg, CancellationToken cancellationToken)
	{
		try
		{
			await CloseSessionAsync(cancellationToken);
		}
		catch (Exception ex)
		{
			await SendOutErrorAsync(ex, cancellationToken);
		}

		await SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	private async ValueTask CloseSessionAsync(CancellationToken cancellationToken)
	{
		_httpClient?.Dispose();
		_httpClient = null;
		_assets.Clear();
		_subscriptions.Clear();
		await UpdatePricesAsync(cancellationToken);
	}
}
