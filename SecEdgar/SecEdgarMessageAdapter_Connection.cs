namespace StockSharp.SecEdgar;

public partial class SecEdgarMessageAdapter : IValidatableObject
{
	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(a => a.UserAgent, a => a.DataEndpoint, a => a.WebsiteEndpoint);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(
		ConnectMessage connectMsg,
		CancellationToken cancellationToken)
	{
		if (_restClient is not null)
			throw new InvalidOperationException(
				LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		_restClient = new(DataEndpoint, WebsiteEndpoint, UserAgent,
			RequestInterval)
		{
			Parent = this,
		};
		try
		{
			await base.ConnectAsync(connectMsg, cancellationToken);
		}
		catch
		{
			_restClient.Dispose();
			_restClient = null;
			throw;
		}
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(
		DisconnectMessage disconnectMsg,
		CancellationToken cancellationToken)
	{
		if (_restClient is null)
			throw new InvalidOperationException(
				LocalizedStrings.ConnectionNotOk);
		_restClient.Dispose();
		_restClient = null;
		ClearState();
		await base.DisconnectAsync(disconnectMsg,
			cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(
		ResetMessage resetMsg,
		CancellationToken cancellationToken)
	{
		_restClient?.Dispose();
		_restClient = null;
		ClearState();
		await base.ResetAsync(resetMsg, cancellationToken);
	}
}
