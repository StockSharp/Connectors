namespace StockSharp.PintuPro;

public partial class PintuProMessageAdapter : IValidatableObject
{
	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
	{
		if (!IsValidEndpoint(RestEndpoint, "https", _defaultRestEndpoint, _productionRestEndpoint, out var productionRest))
			yield return new("Provide the HTTPS REST address for the selected Pintu Pro environment.", [nameof(RestEndpoint)]);

		if (!IsValidEndpoint(WebSocketEndpoint, "wss", _defaultWebSocketEndpoint, _productionWebSocketEndpoint, out var productionSocket))
			yield return new("Provide the WSS address for the selected Pintu Pro environment.", [nameof(WebSocketEndpoint)]);

		if (productionRest != productionSocket)
			yield return new("Use the Pintu Pro production addresses together.", [nameof(RestEndpoint), nameof(WebSocketEndpoint)]);

		if (Key.IsEmpty() && Secret.IsEmpty())
			yield break;

		foreach (var error in this.ValidateRequired(a => a.Key, a => a.Secret))
			yield return error;
	}

	private bool IsValidEndpoint(string address, string scheme, string demoAddress, string productionAddress,
		out bool production)
	{
		production = false;
		if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != scheme ||
			uri.Host.IsEmpty() || !uri.UserInfo.IsEmpty() || !uri.Query.IsEmpty() || !uri.Fragment.IsEmpty())
			return false;

		var normalized = uri.AbsoluteUri.TrimEnd('/');
		if (IsDemo)
			return normalized.EqualsIgnoreCase(demoAddress);

		production = normalized.EqualsIgnoreCase(productionAddress);
		var host = uri.IdnHost.TrimEnd('.');
		return production || (!host.EndsWith(".pintu.pro", StringComparison.OrdinalIgnoreCase) &&
			!host.Split('.').Contains("uat", StringComparer.OrdinalIgnoreCase));
	}

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage connectMsg,
		CancellationToken cancellationToken)
	{
		_ = connectMsg;
		if (_restClient is not null || _socketClient is not null)
			throw new InvalidOperationException(
				LocalizedStrings.NotDisconnectPrevTime);

		if (!await this.ValidateConnectionAsync(cancellationToken))
			return;

		ClearState();
		var socketEndpoint = WebSocketEndpoint;
		try
		{
			_restClient = new(RestEndpoint, Key, Secret) { Parent = this };
			await SendOutConnectionStateAsync(ConnectionStates.Connecting,
				cancellationToken);
			var symbols = await RestClient.GetSymbolsAsync(cancellationToken);
			if (symbols?.Symbols is not { Length: > 0 })
				throw new InvalidDataException(
					"Pintu Pro returned no symbol definitions.");
			RegisterMarkets(symbols.Symbols);

			_socketClient = new(socketEndpoint, RestClient,
				ReConnectionSettings.ReAttemptCount)
			{
				Parent = this,
			};
			_socketClient.BookReceived += OnSocketBookAsync;
			_socketClient.PublicTradeReceived += OnSocketTradeAsync;
			_socketClient.OrderReceived += OnSocketOrderAsync;
			_socketClient.AccountTradeReceived += OnSocketAccountTradeAsync;
			_socketClient.BalanceReceived += OnSocketBalanceAsync;
			_socketClient.Error += OnSocketErrorAsync;
			_socketClient.StateChanged += OnSocketStateAsync;
			if (RestClient.IsCredentialsAvailable)
				await _socketClient.SetPrivateChannelsAsync(true,
					cancellationToken);
			await _socketClient.ConnectAsync(cancellationToken);
			await SendOutConnectionStateAsync(ConnectionStates.Connected,
				cancellationToken);
		}
		catch
		{
			await DisposeClientsAsync(cancellationToken);
			await SendOutConnectionStateAsync(ConnectionStates.Disconnected,
				cancellationToken);
			throw;
		}
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(
		DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		_ = disconnectMsg;
		EnsureConnected();
		await SendOutConnectionStateAsync(ConnectionStates.Disconnecting,
			cancellationToken);
		await DisposeClientsAsync(cancellationToken);
		await SendOutConnectionStateAsync(ConnectionStates.Disconnected,
			cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg,
		CancellationToken cancellationToken)
	{
		await DisposeClientsAsync(cancellationToken);
		await base.ResetAsync(resetMsg, cancellationToken);
	}

	private ValueTask OnSocketErrorAsync(Exception error,
		CancellationToken cancellationToken)
		=> SendOutErrorAsync(error, cancellationToken);

	private async ValueTask OnSocketStateAsync(ConnectionStates state,
		CancellationToken cancellationToken)
	{
		if (state == ConnectionStates.Failed)
		{
			await SendOutConnectionStateAsync(ConnectionStates.Failed,
				cancellationToken);
			return;
		}
		if (state != ConnectionStates.Restored)
			return;
		if (RestClient.IsCredentialsAvailable)
		{
			await RefreshPrivateSnapshotsAsync(cancellationToken);
			await RefreshOrderSnapshotsAsync(cancellationToken);
		}
		await SendOutConnectionStateAsync(ConnectionStates.Restored,
			cancellationToken);
	}

	private async ValueTask RefreshPrivateSnapshotsAsync(
		CancellationToken cancellationToken)
	{
		long[] subscriptions;
		using (_sync.EnterScope())
			subscriptions = [.. _portfolioSubscriptions];

		foreach (var subscriptionId in subscriptions)
			await SendPortfolioSnapshotAsync(subscriptionId, cancellationToken);
	}

	private async ValueTask DisposeClientsAsync(
		CancellationToken cancellationToken)
	{
		var socketClient = _socketClient;
		_socketClient = null;
		if (socketClient is not null)
		{
			try
			{
				await socketClient.DisconnectAsync(cancellationToken);
			}
			catch (Exception error)
			{
				if (!cancellationToken.IsCancellationRequested)
					await SendOutErrorAsync(error, cancellationToken);
			}
			finally
			{
				socketClient.Dispose();
			}
		}

		_restClient?.Dispose();
		_restClient = null;
		ClearState();
	}

	private void DisposeClients()
	{
		_socketClient?.Dispose();
		_socketClient = null;
		_restClient?.Dispose();
		_restClient = null;
		ClearState();
	}
}
