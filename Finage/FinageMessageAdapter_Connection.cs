namespace StockSharp.Finage;

public partial class FinageMessageAdapter : IValidatableObject
{
	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateOneOf(a => a.ApiKey, a => a.StreamingToken).Concat(this.ValidateRequired(
			!ApiKey.IsEmpty() ? a => a.RestEndpoint : null,
			!StreamingToken.IsEmpty() ? a => a.StreamingEndpoint : null));

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(
		ConnectMessage connectMsg,
		CancellationToken cancellationToken)
	{
		if (_restClient is not null || _streamClient is not null)
			throw new InvalidOperationException(
				LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		try
		{
			if (!ApiKey.IsEmpty())
				_restClient = new(RestEndpoint, ApiKey,
					RequestInterval)
				{
					Parent = this,
				};

			if (!StreamingToken.IsEmpty())
			{
				_streamClient = new(StreamingEndpoint,
					StreamingToken)
				{
					Parent = this,
				};
				_streamClient.QuoteReceived += OnStreamQuoteAsync;
				await _streamClient.ConnectAsync(cancellationToken);
			}

			await base.ConnectAsync(connectMsg, cancellationToken);
		}
		catch
		{
			_streamClient?.Dispose();
			_streamClient = null;
			_restClient?.Dispose();
			_restClient = null;
			throw;
		}
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(
		DisconnectMessage disconnectMsg,
		CancellationToken cancellationToken)
	{
		if (_restClient is null && _streamClient is null)
			throw new InvalidOperationException(
				LocalizedStrings.ConnectionNotOk);

		if (_streamClient is not null)
		{
			await _streamClient.DisconnectAsync(cancellationToken);
			_streamClient.Dispose();
			_streamClient = null;
		}

		_restClient?.Dispose();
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
		if (_streamClient is not null)
		{
			await _streamClient.DisconnectAsync(cancellationToken);
			_streamClient.Dispose();
			_streamClient = null;
		}

		_restClient?.Dispose();
		_restClient = null;
		ClearState();
		await base.ResetAsync(resetMsg, cancellationToken);
	}
}
