namespace StockSharp.Bittrex.Native;

using System.IO.Compression;

using Ecng.IO.Compression;

using Microsoft.AspNetCore.SignalR.Client;

sealed class PusherClient : IAsyncDisposable
{
	private sealed record BalanceUpdate([property: JsonProperty("d")] WsBalance Balance);
	private sealed record OrderUpdate([property: JsonProperty("TY")] int Type, [property: JsonProperty("o")] WsOrder Order);

	private readonly HubConnection _connection;

	public PusherClient(string endpoint)
	{
		_connection = new HubConnectionBuilder()
			.WithUrl(endpoint.ThrowIfEmpty(nameof(endpoint)))
			.Build();

		On<WsMarketSummary>("uS", async summary =>
		{
			foreach (var ticker in summary.Tickers ?? [])
				await TickerChanged.InvokeAsync(ticker);
		});

		On<WsOrderBook>("uE", async book =>
		{
			await OrderBookChanged.InvokeAsync(book);

			foreach (var fill in book.Fills ?? [])
				await NewTrade.InvokeAsync(book.Market, fill);
		});

		On<BalanceUpdate>("uB", update => BalanceChanged.InvokeAsync(update.Balance));
		On<OrderUpdate>("uO", update => OrderChanged.InvokeAsync(update.Type, update.Order));
	}

	public event Func<WsTicker, CancellationToken, ValueTask> TickerChanged;
	public event Func<string, WsFill, CancellationToken, ValueTask> NewTrade;
	public event Func<WsOrderBook, CancellationToken, ValueTask> OrderBookChanged;
	public event Func<WsBalance, CancellationToken, ValueTask> BalanceChanged;
	public event Func<int, WsOrder, CancellationToken, ValueTask> OrderChanged;
	public event Func<Exception, CancellationToken, ValueTask> Error;

	public event Func<Exception, Task> Closed
	{
		add => _connection.Closed += value;
		remove => _connection.Closed -= value;
	}

	private void On<T>(string method, Func<T, ValueTask> handler)
	{
		_connection.On<string>(method, async data =>
		{
			try
			{
				var update = await DecodeAsync<T>(data, CancellationToken.None);
				await handler(update);
			}
			catch (Exception ex)
			{
				await Error.InvokeAsync(ex);
			}
		});
	}

	private static async Task<T> DecodeAsync<T>(string data, CancellationToken cancellationToken)
		=> (await data.Base64().UncompressAsync<DeflateStream>(cancellationToken: cancellationToken)).UTF8().DeserializeObject<T>();

	public async Task ConnectAsync(Authenticator authenticator, CancellationToken cancellationToken)
	{
		await _connection.StartAsync(cancellationToken);

		if (authenticator == null)
			return;

		var key = authenticator.Key.UnSecure();
		var challenge = await _connection.InvokeAsync<string>("GetAuthContext", key, cancellationToken);

		if (!await _connection.InvokeAsync<bool>("Authenticate", key, authenticator.MakeSign(challenge), cancellationToken))
			throw new UnauthorizedAccessException();
	}

	public Task<bool> SubscribeToSummaryDeltasAsync(CancellationToken cancellationToken)
		=> _connection.InvokeAsync<bool>("SubscribeToSummaryDeltas", cancellationToken);

	public Task<bool> SubscribeToExchangeDeltasAsync(string market, CancellationToken cancellationToken)
		=> _connection.InvokeAsync<bool>("SubscribeToExchangeDeltas", market, cancellationToken);

	public async Task<WsOrderBook> QueryExchangeStateAsync(string market, CancellationToken cancellationToken)
	{
		var data = await _connection.InvokeAsync<string>("QueryExchangeState", market, cancellationToken);
		return await DecodeAsync<WsOrderBook>(data, cancellationToken);
	}

	public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
