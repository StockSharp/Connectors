namespace StockSharp.Binance;

using System.ComponentModel.DataAnnotations;

using DataType = StockSharp.Messages.DataType;
using System.Threading.Channels;

public partial class BinanceMessageAdapter : IValidatableObject
{
	private readonly Func<Uri, Uri> _resolveEndpoint;
	private HttpClient _httpClient;
	private readonly PusherClient _pusherClient;
	private readonly SynchronizedDictionary<(BinanceSections section, string symbol), (string key, DateTime keyTime)> _listenKeys = [];
	private DateTime? _lastTimeSync;
	private DateTime? _lastSubscriptionSync;

	private static readonly TimeSpan _listenKeyUpdateInterval = TimeSpan.FromMinutes(30);

	/// <summary>
	/// Initializes a new instance of the <see cref="BinanceMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public BinanceMessageAdapter(IdGenerator transactionIdGenerator)
		: this(transactionIdGenerator, null)
	{
	}

	internal BinanceMessageAdapter(IdGenerator transactionIdGenerator, Func<Uri, Uri> resolveEndpoint)
		: base(transactionIdGenerator)
	{
		_resolveEndpoint = resolveEndpoint;
		HeartbeatInterval = TimeSpan.FromSeconds(2);

		this.AddMarketDataSupport();
		this.AddTransactionalSupport();
		this.RemoveSupportedMessage(MessageTypes.OrderReplace);
		this.RemoveSupportedMessage(MessageTypes.OrderGroupCancel);

		this.AddSupportedMarketDataType(DataType.Ticks);
		this.AddSupportedMarketDataType(DataType.MarketDepth);
		this.AddSupportedMarketDataType(DataType.Level1);
		this.AddSupportedMarketDataType(DataType.OrderLog);
		this.AddSupportedCandleTimeFrames(AllTimeFrames);

		_pusherClient = new(ReConnectionSettings.WorkingTime) { Parent = this };
	}

	internal Uri ResolveEndpoint(Uri endpoint) => _resolveEndpoint?.Invoke(endpoint) ?? endpoint;

	/// <inheritdoc />
	public override bool IsAllDownloadingSupported(DataType dataType)
		=> dataType == DataType.Securities || dataType == DataType.Transactions || dataType == DataType.PositionChanges || base.IsAllDownloadingSupported(dataType);

	/// <inheritdoc />
	public override bool IsSupportCandlesUpdates(MarketDataMessage subscription) => true;

	/// <inheritdoc />
	public override bool IsSupportOrderBookIncrements => true;

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.Binance, BoardCodes.BinanceCoin, BoardCodes.BinanceFut];

	private void SubscribePusherClient()
	{
		_pusherClient.StateChanged += SendOutConnectionStateAsync;
		_pusherClient.Error += SendOutErrorAsync;
		_pusherClient.TickerChanged += SessionOnTickerChanged;
		_pusherClient.OrderBookChanged += SessionOnOrderBookChanged;
		_pusherClient.NewOrderLog += SessionOnNewOrderLog;
		_pusherClient.NewTrade += SessionOnNewTrade;
		_pusherClient.NewCandle += SessionOnNewCandle;
		_pusherClient.NewExecutionReport += SessionOnNewExecutionReport;
		_pusherClient.AccountUpdated += SessionOnAccountUpdated;
	}

	private void UnsubscribePusherClient()
	{
		_pusherClient.StateChanged -= SendOutConnectionStateAsync;
		_pusherClient.Error -= SendOutErrorAsync;
		_pusherClient.TickerChanged -= SessionOnTickerChanged;
		_pusherClient.OrderBookChanged -= SessionOnOrderBookChanged;
		_pusherClient.NewOrderLog -= SessionOnNewOrderLog;
		_pusherClient.NewTrade -= SessionOnNewTrade;
		_pusherClient.NewCandle -= SessionOnNewCandle;
		_pusherClient.NewExecutionReport -= SessionOnNewExecutionReport;
		_pusherClient.AccountUpdated -= SessionOnAccountUpdated;
	}

	private IEnumerable<BinanceSections> AccountSections => Sections.Where(s => s != BinanceSections.Margin || !IsDemo);

	private IEnumerable<BinanceSections> NonMarginSections => Sections.Where(s => s != BinanceSections.Margin);

	private async Task<string> EnsureListenKey(BinanceSections section, string isolatedSymbol, CancellationToken cancellationToken)
	{
		CheckSectionSymbol(section, isolatedSymbol);

		var key = (section, isolatedSymbol);

		if (_listenKeys.TryGetValue(key, out var lk))
		{
			if ((DateTime.UtcNow - lk.keyTime) > _listenKeyUpdateInterval)
			{
				this.AddDebugLog("refreshing listen key ({0}, {1})", section, isolatedSymbol);
				await _httpClient.PingListenKey(section, cancellationToken);
				_listenKeys[key] = (lk.key, DateTime.UtcNow);
			}
		}
		else
		{
			this.AddInfoLog("creating listen key ({0}, {1})", section, isolatedSymbol);
			var listenerKey = await _httpClient.CreateListenKey(section, cancellationToken);
			lk = (listenerKey, DateTime.UtcNow);
			_listenKeys[key] = lk;
		}

		return lk.key;
	}

	private async Task SubscribeAccount(BinanceSections section, string isolatedSymbol, CancellationToken cancellationToken)
	{
		this.AddDebugLog("subscribe account ({0}, {1})", section, isolatedSymbol);

		if(_pusherClient.IsAccountSubscribed(section, isolatedSymbol))
			return;

		if (section == BinanceSections.Margin)
		{
			await _pusherClient.SubscribeSpotAccountAsync(_httpClient, cancellationToken, section, isolatedSymbol);
			return;
		}

		var listenKey = await EnsureListenKey(section, isolatedSymbol, cancellationToken);

		await SubscribeAccount(section, isolatedSymbol, listenKey, cancellationToken);
	}

	private async Task SubscribeAccount(BinanceSections section, string isolatedSymbol, string listenKey, CancellationToken cancellationToken)
	{
		const int attempts = 5;

		for (var i = 0; i < attempts; i++)
		{
			try
			{
				if (i > 0)
					await IterationInterval.Delay(cancellationToken);

				await _pusherClient.SubscribeAccount(section, isolatedSymbol, listenKey, cancellationToken);
				this.AddDebugLog("subscribe OK ({0}, {1})", section, isolatedSymbol);

				break;
			}
			catch (Exception e)
			{
				if (cancellationToken.IsCancellationRequested)
					throw;

				this.AddWarningLog("subscribe error ({0}, {1}): {2}", section, isolatedSymbol, e);

				await _pusherClient.UnSubscribeAccount(section, isolatedSymbol, cancellationToken);

				if (i == attempts - 1)
					throw;
			}
		}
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

		var isTransactional = this.IsTransactional();
		if (_httpClient != null)
			throw new InvalidOperationException(LocalizedStrings.NotDisconnectPrevTime);

		var httpClient = new HttpClient(Key, Secret, IsDemo) { Parent = this };
		_httpClient = httpClient;

		SubscribePusherClient();

		try
		{
			await httpClient.RefreshTimeDiff(cancellationToken);
			if (isTransactional)
			{
				if (Sections.Contains(BinanceSections.Spot))
					await _pusherClient.SubscribeSpotAccountAsync(httpClient, cancellationToken);

				foreach (var section in AccountSections.Where(s => s != BinanceSections.Spot))
				{
					try
					{
						await SubscribeAccount(section, null, cancellationToken);
					}
					catch (Exception ex) when (!cancellationToken.IsCancellationRequested && Sections.Count() > 1)
					{
						this.AddErrorLog(ex);
					}
				}
			}
		}
		catch
		{
			await _pusherClient.DisconnectAllAsync(CancellationToken.None);
			httpClient.Dispose();
			if (ReferenceEquals(_httpClient, httpClient))
			{
				UnsubscribePusherClient();
				_httpClient = null;
			}
			throw;
		}

		_lastSubscriptionSync = _lastTimeSync = DateTime.UtcNow;

		_snapshotRequests = Channel.CreateUnbounded<DepthInfo>(new UnboundedChannelOptions
		{
			SingleReader = true,
			SingleWriter = false
		});

		_ = StartSnapshotsThread(httpClient, _snapshotRequests.Reader, cancellationToken);

		await SendOutMessageAsync(new ConnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask DisconnectAsync(DisconnectMessage disconnectMsg, CancellationToken cancellationToken)
	{
		var httpClient = _httpClient ?? throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

		try
		{
			await _pusherClient.DisconnectAllAsync(cancellationToken);
		}
		catch (Exception ex)
		{
			if (!cancellationToken.IsCancellationRequested)
				this.AddErrorLog(ex);
		}

		if (_listenKeys.Count > 0)
		{
			if (!RemoveListenKeyOnDisconnect)
			{
				_listenKeys.Clear();
			}
			else
			{
				foreach (var pair in _listenKeys.CopyAndClear())
				{
					try
					{
						await httpClient.DeleteListenKey(pair.Key.section, cancellationToken);
					}
					catch (Exception ex)
					{
						if (!cancellationToken.IsCancellationRequested)
							this.AddErrorLog(ex);
					}
				}
			}
		}

		httpClient.Dispose();
		if (ReferenceEquals(_httpClient, httpClient))
		{
			UnsubscribePusherClient();
			StopSnapshots();
			_httpClient = null;
		}

		await SendOutMessageAsync(new DisconnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask ResetAsync(ResetMessage resetMsg, CancellationToken cancellationToken)
	{
		var httpClient = _httpClient;
		try
		{
			UnsubscribePusherClient();
			await _pusherClient.DisconnectAllAsync(cancellationToken);
		}
		catch (Exception ex)
		{
			await SendOutErrorAsync(ex, cancellationToken);
		}

		if (httpClient is not null)
		{
			try
			{
				httpClient.Dispose();
			}
			catch (Exception ex)
			{
				await SendOutErrorAsync(ex, cancellationToken);
			}

			if (ReferenceEquals(_httpClient, httpClient))
				_httpClient = null;
		}

		_algoOrders.Clear();
		_listenKeys.Clear();

		_candleTransactions.Clear();
		StopSnapshots();

		_lastSubscriptionSync = _lastTimeSync = null;

		await SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override void DisposeManaged()
	{
		UnsubscribePusherClient();
		StopSnapshots();
		_pusherClient.Dispose();
		_httpClient?.Dispose();
		base.DisposeManaged();
	}

	/// <inheritdoc />
	protected override async ValueTask TimeAsync(TimeMessage timeMsg, CancellationToken cancellationToken)
	{
		await _pusherClient.RefreshMarginTokensAsync(cancellationToken);

		if (_listenKeys.Count > 0)
		{
			foreach (var ((section, isolatedSymbol), _) in _listenKeys)
			{
				try
				{
					await EnsureListenKey(section, isolatedSymbol, cancellationToken);
				}
				catch (Exception ex)
				{
					if (!cancellationToken.IsCancellationRequested)
						this.AddErrorLog(ex);

					// This listenKey does not exist
					if (ex.Message.ContainsIgnoreCase("not exist"))
					{
						try
						{
							this.AddInfoLog("creating listen key ({0}, {1})", section, isolatedSymbol);
							var listenKey = await _httpClient.CreateListenKey(section, cancellationToken);
							_listenKeys[(section, isolatedSymbol)] = (listenKey, DateTime.UtcNow);

							await SubscribeAccount(section, isolatedSymbol, listenKey, cancellationToken);
						}
						catch (Exception ex1)
						{
							if (!cancellationToken.IsCancellationRequested)
								this.AddErrorLog(ex1);
						}
					}
				}
			}
		}

		var now = DateTime.UtcNow;
		if ((now - _lastTimeSync) > TimeSpan.FromHours(1))
		{
			_lastTimeSync = now;
			await _httpClient.RefreshTimeDiff(cancellationToken);
		}

		if ((now - _lastSubscriptionSync) > TimeSpan.FromSeconds(5))
		{
			_lastSubscriptionSync = now;
			await _pusherClient.ProcessSubscriptions(cancellationToken);
		}
	}
}