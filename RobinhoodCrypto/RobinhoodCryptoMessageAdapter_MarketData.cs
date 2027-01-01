namespace StockSharp.RobinhoodCrypto;

public sealed partial class RobinhoodCryptoMessageAdapter
{
	/// <inheritdoc />
	protected override async ValueTask SecurityLookupAsync(SecurityLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		await SendSubscriptionReplyAsync(lookupMsg.TransactionId, cancellationToken);
		var types = lookupMsg.GetSecurityTypes();
		var skip = lookupMsg.Skip ?? 0;
		var count = lookupMsg.Count ?? long.MaxValue;
		foreach (var pair in Pairs.Values.OrderBy(p => p.Symbol, StringComparer.Ordinal))
		{
			if (count <= 0)
				break;

			var security = new SecurityMessage
			{
				SecurityId = ToSecurityId(pair.Symbol),
				OriginalTransactionId = lookupMsg.TransactionId,
				Name = $"{pair.AssetCode}/{pair.QuoteCode}",
				ShortName = pair.Symbol,
				SecurityType = SecurityTypes.CryptoCurrency,
				PriceStep = pair.QuoteIncrement,
				VolumeStep = pair.AssetIncrement,
				MaxVolume = pair.MaxOrderSize,
				Currency = Enum.TryParse<CurrencyTypes>(pair.QuoteCode, true, out var currency) ? currency : null,
			};
			if (!security.IsMatch(lookupMsg, types) || skip-- > 0)
				continue;

			await SendOutMessageAsync(security, cancellationToken);
			count--;
		}

		await SendSubscriptionResultAsync(lookupMsg, cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask OnLevel1SubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		Quote last = null;
		return SubscribeAsync(mdMsg, async token =>
		{
			if (mdMsg.From != null || mdMsg.To != null)
				throw new NotSupportedException("Robinhood Crypto provides current quotes only.");

			var symbol = GetPair(mdMsg.SecurityId).Symbol;
			var quotes = await Client.GetAsync<Quote>($"marketdata/best_bid_ask/?symbol={Uri.EscapeDataString(symbol)}", token);
			var quote = quotes.Single(q => q.Symbol == symbol);
			if (quote == last)
				return;

			await SendOutMessageAsync(new Level1ChangeMessage
			{
				SecurityId = ToSecurityId(symbol),
				OriginalTransactionId = mdMsg.TransactionId,
				ServerTime = CurrentTime,
			}
			.TryAdd(Level1Fields.BestBidPrice, quote.Bid)
			.TryAdd(Level1Fields.BestAskPrice, quote.Ask), token);
			last = quote;
		}, cancellationToken);
	}

	private Dictionary<string, TradingPair> Pairs => _pairs ?? throw new InvalidOperationException(LocalizedStrings.ConnectionNotOk);

	private static SecurityId ToSecurityId(string symbol) => new() { BoardCode = BoardCode, SecurityCode = symbol };

	private TradingPair GetPair(SecurityId id)
	{
		if (!ValidateSecurityId(id) || id.SecurityCode.IsEmpty() || !Pairs.TryGetValue(id.SecurityCode, out var pair))
			throw new ArgumentException($"Unknown Robinhood Crypto instrument {id}.", nameof(id));

		return pair;
	}
}
