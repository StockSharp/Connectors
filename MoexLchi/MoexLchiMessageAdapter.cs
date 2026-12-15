namespace StockSharp.MoexLchi;

using Ecng.Serialization;

/// <summary>
/// The message adapter for <see cref="MoexLchi"/>.
/// </summary>
[MediaIcon(Media.MediaNames.moexlchi)]
[Doc("topics/api/connectors/russia/lci.html")]
[Display(
	ResourceType = typeof(LocalizedStrings),
	Name = LocalizedStrings.LchiKey,
	Description = LocalizedStrings.MarketDataConnectorKey,
	GroupName = LocalizedStrings.RussiaKey)]
[MessageAdapterCategory(MessageAdapterCategories.Russia | MessageAdapterCategories.History |
	MessageAdapterCategories.Free | MessageAdapterCategories.OrderLog)]
public partial class MoexLchiMessageAdapter : HistoricalMessageAdapter
{
	private const string _defaultFtpHost = "ftp.moex.com";

	private readonly SynchronizedDictionary<DateTime, CompetitionYear> _competitions = [];

	static MoexLchiMessageAdapter()
	{
		const int beginYear = 2013;
		const int endYear = 2023;

		_allYears = new DateTime[endYear - beginYear + 1];

		for (var i = 0; i < _allYears.Length; i++)
			_allYears[i] = new DateTime(beginYear + i, 1, 1);
	}

	private static readonly DateTime[] _allYears;

	/// <summary>
	/// All years when the contest held.
	/// </summary>
	public static IEnumerable<DateTime> AllYears => _allYears;

	/// <summary>MOEX contest FTP host.</summary>
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.FtpHostKey,
		Description = LocalizedStrings.MoexContestFtpHostDescKey,
		GroupName = LocalizedStrings.AddressesKey)]
	public string FtpHost { get; set; } = _defaultFtpHost;

	/// <summary>
	/// Initializes a new instance of the <see cref="MoexLchiMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public MoexLchiMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		this.AddSupportedMessage(MessageTypes.MarketData, true);

		this.AddSupportedMarketDataType(DataType.OrderLog);
	}

	/// <inheritdoc />
	protected override ValueTask ResetAsync(ResetMessage message, CancellationToken cancellationToken)
	{
		_competitions.Clear();

		return SendOutMessageAsync(new ResetMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask ConnectAsync(ConnectMessage message, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new ConnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override ValueTask DisconnectAsync(DisconnectMessage message, CancellationToken cancellationToken)
	{
		return SendOutMessageAsync(new DisconnectMessage(), cancellationToken);
	}

	/// <inheritdoc />
	protected override async ValueTask OnOrderLogSubscriptionAsync(MarketDataMessage mdMsg, CancellationToken cancellationToken)
	{
		if (mdMsg == null)
			throw new ArgumentNullException(nameof(mdMsg));

		await SendSubscriptionReplyAsync(mdMsg.TransactionId, cancellationToken);

		if (!mdMsg.IsSubscribe)
			return;

		var from = mdMsg.From;
		var to = mdMsg.To;

		if (from == null)
		{
			if (to == null)
			{
				await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
				return;
			}

			from = to;
		}

		if (to == null)
			to = DateTime.UtcNow;

		var remaining = mdMsg.Count ?? long.MaxValue;
		if (remaining > 0 && from <= to)
		{
			await foreach (var trade in ReadTradesAsync(mdMsg.Class, from.Value, to.Value, cancellationToken))
			{
				trade.OriginalTransactionId = mdMsg.TransactionId;
				await SendOutMessageAsync(trade, cancellationToken);
				if (--remaining == 0)
					break;
			}
		}

		await SendSubscriptionFinishedAsync(mdMsg.TransactionId, cancellationToken);
	}

	private async IAsyncEnumerable<ExecutionMessage> ReadTradesAsync(string participant, DateTime from, DateTime to,
		[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
	{
		foreach (var year in AllYears.Where(y => y.Year >= from.Year && y.Year <= to.Year))
		{
			var comp = Get(year);
			var members = participant.IsEmpty() ? await comp.GetMembers(cancellationToken) : [participant];
			var days = await comp.GetDays(cancellationToken);
			foreach (var day in days)
			{
				// The folder names refer to the Moscow trading day.
				var start = DateTime.SpecifyKind(day, DateTimeKind.Unspecified).ApplyMoscow().UtcDateTime;
				if (from >= start.AddDays(1))
					continue;

				if (to < start)
					break;

				foreach (var member in members)
				{
					foreach (var trade in await comp.GetTradesAsync(member, day, cancellationToken))
					{
						if (trade.ServerTime >= from && trade.ServerTime <= to)
							yield return trade;
					}
				}
			}
		}
	}

	private CompetitionYear Get(DateTime year)
	{
		return _competitions.SafeAdd(new DateTime(year.Year, 1, 1),
			key => new CompetitionYear(key, FtpHost));
	}

	/// <inheritdoc />
	public override async Task SaveAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.SaveAsync(storage, cancellationToken);
		storage.Set(nameof(FtpHost), FtpHost);
	}

	/// <inheritdoc />
	public override async Task LoadAsync(SettingsStorage storage, CancellationToken cancellationToken)
	{
		await base.LoadAsync(storage, cancellationToken);
		FtpHost = storage.GetValue(nameof(FtpHost), FtpHost);
	}
}
