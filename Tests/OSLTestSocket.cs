namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using StockSharp.OSL.Native;

sealed class OSLTestSocket : ISocketTransport
{
	private Func<string, CancellationToken, ValueTask> _receive;

	public bool IsConnected { get; set; }
	public int Connections { get; private set; }
	public string Url { get; private set; }
	public List<JObject> Requests { get; } = [];
	public string Reject { get; set; }

	public ValueTask ConnectAsync(string url, Func<string, CancellationToken, ValueTask> receive,
		Func<Exception, CancellationToken, ValueTask> error, CancellationToken token)
	{
		Url = url;
		_receive = receive;
		IsConnected = true;
		Connections++;
		return default;
	}

	public ValueTask ReceiveAsync(string text, CancellationToken token) => _receive(text, token);

	public async ValueTask SendAsync(string text, CancellationToken token)
	{
		if (text == "ping")
		{
			await ReceiveAsync("pong", token);
			return;
		}

		var request = JObject.Parse(text);
		Requests.Add(request);
		var op = (string)request["op"];
		if (op == Reject)
		{
			await ReceiveAsync("""{"event":"error","code":"30005","msg":"Denied"}""", token);
		}
		else if (op == "login")
		{
			await ReceiveAsync("""{"event":"login","code":"0"}""", token);
		}
		else if (op == "subscribe")
		{
			foreach (var arg in request["args"])
				await ReceiveAsync(new JObject { ["event"] = op, ["arg"] = arg }.ToString(), token);
		}
	}

	public void Dispose() => IsConnected = false;
}
