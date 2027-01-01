namespace StockSharp.RobinhoodCrypto;

public sealed partial class RobinhoodCryptoMessageAdapter
{
	/// <inheritdoc />
	protected override ValueTask PortfolioLookupAsync(PortfolioLookupMessage lookupMsg, CancellationToken cancellationToken)
	{
		var announced = new Dictionary<string, Account>();
		var positions = new Dictionary<(string Account, SecurityId Id), Holding>();

		bool Matches(SecurityId id) => (lookupMsg.SecurityId == null || lookupMsg.SecurityId == id) &&
			(lookupMsg.SecurityIds.Length == 0 || lookupMsg.SecurityIds.Contains(id));

		return SubscribeAsync(lookupMsg, async token =>
		{
			foreach (var account in await AccountsAsync(lookupMsg.PortfolioName, token))
			{
				var number = account.AccountNumber;
				if (announced.GetValueOrDefault(number) != account)
				{
					await SendOutMessageAsync(new PortfolioMessage
					{
						PortfolioName = number,
						BoardCode = BoardCode,
						Currency = Enum.TryParse<CurrencyTypes>(account.BuyingPowerCurrency, true, out var currency) ? currency : null,
						OriginalTransactionId = lookupMsg.TransactionId,
					}, token);
					if (Matches(SecurityId.Money) && account.BuyingPower is decimal buyingPower)
						await SendOutMessageAsync(new PositionChangeMessage
						{
							PortfolioName = number,
							SecurityId = SecurityId.Money,
							ServerTime = CurrentTime,
							OriginalTransactionId = lookupMsg.TransactionId,
						}.TryAdd(PositionChangeTypes.CurrentValue, buyingPower, true), token);

					announced[number] = account;
				}

				var holdings = await Client.GetAsync<Holding>($"trading/holdings/?account_number={Uri.EscapeDataString(number)}", token);
				var current = new HashSet<SecurityId>();

				async ValueTask SendPositionAsync(SecurityId id, decimal available, decimal blocked)
				{
					await SendOutMessageAsync(new PositionChangeMessage
					{
						PortfolioName = number,
						SecurityId = id,
						ServerTime = CurrentTime,
						OriginalTransactionId = lookupMsg.TransactionId,
					}
					.TryAdd(PositionChangeTypes.CurrentValue, available, true)
					.TryAdd(PositionChangeTypes.BlockedValue, blocked, true), token);
				}

				foreach (var holding in holdings)
				{
					if (holding.AccountNumber != number || holding.AssetCode.IsEmpty())
						throw new InvalidDataException("Invalid Robinhood Crypto holding.");

					var symbol = Pairs.Values.FirstOrDefault(p => p.AssetCode == holding.AssetCode && p.QuoteCode == "USD")?.Symbol;
					var id = ToSecurityId(symbol ?? holding.AssetCode);
					if (!Matches(id))
						continue;

					current.Add(id);
					if (positions.GetValueOrDefault((number, id)) == holding)
						continue;

					var available = holding.QuantityAvailableForTrading;
					await SendPositionAsync(id, available, holding.TotalQuantity - available);
					positions[(number, id)] = holding;
				}

				foreach (var key in positions.Keys.Where(k => k.Account == number && !current.Contains(k.Id)).ToArray())
				{
					await SendPositionAsync(key.Id, 0, 0);
					positions.Remove(key);
				}
			}
		}, cancellationToken);
	}
}
