namespace StockSharp.OSL.Native;

interface ISocketTransport : IDisposable
{
	bool IsConnected { get; }

	ValueTask ConnectAsync(string url, Func<string, CancellationToken, ValueTask> receive,
		Func<Exception, CancellationToken, ValueTask> error, CancellationToken token);

	ValueTask SendAsync(string text, CancellationToken token);
}
