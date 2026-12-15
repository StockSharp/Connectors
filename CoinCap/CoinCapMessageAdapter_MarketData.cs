namespace StockSharp.CoinCap;

public partial class CoinCapMessageAdapter
{
	private readonly Dictionary<string, string> _assets = new(StringComparer.OrdinalIgnoreCase);
	private readonly CachedSynchronizedDictionary<long, (string Asset, SecurityId Id)> _subscriptions = new();
	private PricesPusherClient _pricesPusher;

	private static bool IsValid(Asset asset)
		=> !asset.Slug.IsEmpty() && !asset.Symbol.IsEmpty() && !asset.Symbol.Contains('/');

	private async ValueTask<string> ResolveAssetAsync(SecurityId id, CancellationToken cancellationToken)
	{
		// CoinCap v3 publishes one aggregate USD price per asset, never a venue trade.
		if (!id.IsAssociated(BoardCodes.CoinCap) || id.SecurityCode?.Split('/') is not [var symbol, var quote]
			|| symbol.IsEmpty() || !quote.EqualsIgnoreCase("USD"))
			return null;

		if (_assets.TryGetValue(symbol, out var slug))
			return slug;

		await foreach (var asset in _httpClient.GetAssetsAsync(symbol, cancellationToken))
		{
			if (IsValid(asset) && asset.Symbol.EqualsIgnoreCase(symbol))
				return _assets[symbol] = asset.Slug;
		}

		return null;
	}

	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);

		var secTypes = lookupMsg.GetSecurityTypes();
		var skip = Math.Max(0, lookupMsg.Skip ?? 0);
		var left = lookupMsg.Count ?? long.MaxValue;
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		await foreach (var asset in _httpClient.GetAssetsAsync(lookupMsg.SecurityId.SecurityCode?.Split('/')[0], cancellationToken))
		{
			if (!IsValid(asset) || !seen.Add(asset.Symbol))
				continue;

			// A symbol can be shared by multiple assets. Keep the first ranked slug.
			_assets.TryAdd(asset.Symbol, asset.Slug);
			var security = new SecurityMessage
			{
				SecurityId = new SecurityId
				{
					SecurityCode = $"{asset.Symbol.ToUpperInvariant()}/USD",
					BoardCode = BoardCodes.CoinCap,
				},
				Name = asset.Name,
				OriginalTransactionId = lookupMsg.TransactionId,
			}.FillDefaultCryptoFields();

			if (!security.IsMatch(lookupMsg, secTypes) || skip-- > 0)
				continue;

			await SendOutMessageAsync(security, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		if (!mdMsg.IsSubscribe)
		{
			await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

			if (_subscriptions.TryGetValue(mdMsg.OriginalTransactionId, out var original))
			{
				_subscriptions.Remove(mdMsg.OriginalTransactionId);

				if (!_subscriptions.CachedValues.Any(s => s.Asset == original.Asset))
					await UpdatePricesAsync(cancellationToken);
			}

			return;
		}

		var asset = await ResolveAssetAsync(mdMsg.SecurityId, cancellationToken);
		if (asset == null)
		{
			await SendSubscriptionNotSupportedAsync(mdMsg.TransactionId, cancellationToken);
			return;
		}

		var first = !_subscriptions.CachedValues.Any(s => s.Asset == asset);
		_subscriptions.Add(mdMsg.TransactionId, (asset, mdMsg.SecurityId));

		if (first)
		{
			try
			{
				await UpdatePricesAsync(cancellationToken);
			}
			catch
			{
				_subscriptions.Remove(mdMsg.TransactionId);
				throw;
			}
		}

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);
		await SendSubscriptionResultAsync(mdMsg, cancellationToken);
	}

	private async ValueTask UpdatePricesAsync(CancellationToken cancellationToken)
	{
		var previous = _pricesPusher;
		var assets = _subscriptions.CachedValues.Select(s => s.Asset).Distinct().ToArray();
		PricesPusherClient next = null;

		if (assets.Length > 0)
		{
			next = new(WebSocketEndpoint, assets, Token, ReConnectionSettings.AttemptCount, ReConnectionSettings.WorkingTime) { Parent = this };
			next.PricesChanged += OnPricesChanged;
			next.Error += SendOutErrorAsync;

			try
			{
				await next.ConnectAsync(cancellationToken);
			}
			catch
			{
				next.Dispose();
				throw;
			}
		}

		_pricesPusher = next;
		if (previous == null)
			return;

		previous.PricesChanged -= OnPricesChanged;
		previous.Error -= SendOutErrorAsync;

		try
		{
			await previous.DisconnectAsync(cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			await SendOutErrorAsync(ex, cancellationToken);
		}
		finally
		{
			previous.Dispose();
		}
	}

	private async ValueTask OnPricesChanged(IDictionary<string, decimal> prices, CancellationToken cancellationToken)
	{
		foreach (var (id, subscription) in _subscriptions.CachedPairs)
		{
			if (prices.TryGetValue(subscription.Asset, out var price))
			{
				await SendOutMessageAsync(new Level1ChangeMessage
				{
					SecurityId = subscription.Id,
					OriginalTransactionId = id,
					ServerTime = CurrentTime,
				}.TryAdd(Level1Fields.LastTradePrice, price), cancellationToken);
			}
		}
	}

	/// <inheritdoc />
	protected override async ValueTask OnTFCandlesSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		if (!mdMsg.IsSubscribe)
		{
			await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);
			return;
		}

		var tf = mdMsg.GetTimeFrame();
		var asset = await ResolveAssetAsync(mdMsg.SecurityId, cancellationToken);
		if (asset == null || !Extensions.TimeFrames.TryGetValue(tf, out var interval))
		{
			await SendSubscriptionNotSupportedAsync(mdMsg.TransactionId, cancellationToken);
			return;
		}

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		var left = mdMsg.Count ?? long.MaxValue;
		var candles = await _httpClient.GetCandlesAsync(asset, interval, mdMsg.From, mdMsg.To, cancellationToken);

		foreach (var candle in candles.OrderBy(c => c.Period))
		{
			if (candle.Period == default || candle.Open == null || candle.High == null || candle.Low == null || candle.Close == null)
				throw new InvalidOperationException(LocalizedStrings.InvalidValue);

			if (candle.Period < mdMsg.From || candle.Period > mdMsg.To || candle.Period + tf > CurrentTime)
				continue;

			await SendOutMessageAsync(new TimeFrameCandleMessage
			{
				SecurityId = mdMsg.SecurityId,
				TypedArg = tf,
				OpenPrice = candle.Open.Value,
				ClosePrice = candle.Close.Value,
				HighPrice = candle.High.Value,
				LowPrice = candle.Low.Value,
				TotalVolume = candle.Volume ?? 0,
				OpenTime = candle.Period,
				State = CandleStates.Finished,
				OriginalTransactionId = mdMsg.TransactionId,
			}, cancellationToken);

			if (--left <= 0)
				break;
		}

		await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
	}
}
