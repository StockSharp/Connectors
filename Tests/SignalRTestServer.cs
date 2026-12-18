namespace StockSharp.Connectors.Tests;

using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using StockSharp.Messages;

static class SignalRTestServer
{
	public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	public static WebApplication Create(bool messagePack = false)
	{
		var builder = WebApplication.CreateSlimBuilder();
		builder.Logging.ClearProviders();
		builder.WebHost.UseUrls("http://127.0.0.1:0");

		var signalR = builder.Services.AddSignalR();
		if (messagePack)
			signalR.AddMessagePackProtocol();

		return builder.Build();
	}

	public static IHubClients Clients<THub>(this WebApplication app)
		where THub : Hub
		=> app.Services.GetRequiredService<IHubContext<THub>>().Clients;

	public static async Task<long> SubscribeOnlineAsync<T>(this MarketDataTestHarness harness, T message, CancellationToken cancellationToken)
		where T : Message, ISubscriptionMessage
	{
		var reader = harness.CreateReader();
		var id = message.TransactionId = harness.Adapter.TransactionIdGenerator.GetNextId();
		message.IsSubscribe = true;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(Timeout);
		await harness.Adapter.SendInMessageAsync(message, timeout.Token);

		var response = await reader.WaitAsync<SubscriptionResponseMessage>(m => m.OriginalTransactionId == id, Timeout, timeout.Token);
		if (response.Error != null)
			ExceptionDispatchInfo.Throw(response.Error);

		var result = await reader.WaitAsync<Message>(m => m switch
		{
			SubscriptionOnlineMessage online => online.OriginalTransactionId == id,
			SubscriptionResponseMessage reply => reply.OriginalTransactionId == id && reply.Error != null,
			_ => false,
		}, Timeout, timeout.Token);

		if (result is SubscriptionResponseMessage failed)
			ExceptionDispatchInfo.Throw(failed.Error);

		return id;
	}
}
