namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Drift;
using StockSharp.Localization;
using StockSharp.Messages;

using DataType = StockSharp.Messages.DataType;

/// <summary>Checks Drift archive metadata, stored profiles and offline operation.</summary>
[TestClass]
public class DriftArchiveTests : BaseTestClass
{
	/// <summary>Checks that the original board and package identify only archived market data.</summary>
	[TestMethod]
	public async Task ArchivedMarketDataKeepsItsIdentifiers()
	{
		using var adapter = new DriftMessageAdapter(new IncrementalIdGenerator());
		var display = (DisplayAttribute)TypeDescriptor.GetAttributes(adapter)[typeof(DisplayAttribute)];
		AreEqual(LocalizedStrings.Drift, display.GetName());
		AreEqual(LocalizedStrings.Archives, display.GetDescription());
		AreEqual("E880E2C0-44B6-4E93-A80A-C155448C9FD9", adapter.GetType().Assembly.GetCustomAttribute<GuidAttribute>().Value);
		AreEqual("Drift", adapter.StorageName);
		AreEqual("DRIFT", adapter.AssociatedBoards.Single());
		IsTrue(adapter.Categories.HasFlag(MessageAdapterCategories.History));
		IsFalse(adapter.Categories.HasFlag(MessageAdapterCategories.RealTime));
		IsFalse(adapter.Categories.HasFlag(MessageAdapterCategories.Transactions));
		IsFalse(adapter.IsTransactional());
		IsFalse(adapter.IsAllDownloadingSupported(DataType.Transactions));
		IsFalse(adapter.IsAllDownloadingSupported(DataType.PositionChanges));
		IsTrue(adapter.IsAllDownloadingSupported(DataType.Securities));

		var types = new List<DataType>();
		await foreach (var type in adapter.GetSupportedMarketDataTypesAsync(default, null, null).WithCancellation(CancellationToken))
			types.Add(type);

		foreach (var expected in new[] { DataType.Level1, DataType.MarketDepth, DataType.Ticks })
			IsTrue(types.Contains(expected), expected.ToString());

		foreach (var frame in DriftMessageAdapter.AllTimeFrames)
			IsTrue(types.Contains(frame.TimeFrame()), frame.ToString());
	}

	/// <summary>Restoring all settings must not restore permissions to submit orders.</summary>
	[TestMethod]
	public async Task StoredTradingProfileRetainsSettingsWithoutTrading()
	{
		using var saved = new DriftMessageAdapter(new IncrementalIdGenerator())
		{
			WalletAddress = "sample-wallet",
			AccountAddress = "sample-account",
			PrivateKey = "sample-key".Secure(),
			DataApiEndpoint = "https://data.example",
			DataSocketEndpoint = "wss://data.example/ws",
			DlobEndpoint = "https://book.example",
			DlobSocketEndpoint = "wss://book.example/ws",
			PollingInterval = TimeSpan.FromSeconds(7),
			MarketDepth = 23,
			HistoryLimit = 64,
			IsSimulationEnabled = false,
		};
		saved.AddTransactionalSupport();
		IsTrue(saved.IsTransactional());

		using var restored = new DriftMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(saved, restored, CancellationToken);
		AreEqual(saved.Id, restored.Id);
		AreEqual(saved.WalletAddress, restored.WalletAddress);
		AreEqual(saved.AccountAddress, restored.AccountAddress);
		IsTrue(saved.PrivateKey.UnSecure() == restored.PrivateKey.UnSecure());
		AreEqual(saved.DataApiEndpoint, restored.DataApiEndpoint);
		AreEqual(saved.DataSocketEndpoint, restored.DataSocketEndpoint);
		AreEqual(saved.DlobEndpoint, restored.DlobEndpoint);
		AreEqual(saved.DlobSocketEndpoint, restored.DlobSocketEndpoint);
		AreEqual(saved.PollingInterval, restored.PollingInterval);
		AreEqual(saved.MarketDepth, restored.MarketDepth);
		AreEqual(saved.HistoryLimit, restored.HistoryLimit);
		AreEqual(saved.IsSimulationEnabled, restored.IsSimulationEnabled);
		IsTrue(restored.IsMessageSupported(MessageTypes.MarketData));
		IsTrue(restored.IsMessageSupported(MessageTypes.SecurityLookup));
		IsFalse(restored.IsTransactional());
		IsFalse(restored.SupportedInMessages.Intersect(StockSharp.Messages.Extensions.TransactionalMessageTypes).Any());
	}

	/// <summary>Refuses connections before parsing a saved signing key or contacting either API.</summary>
	/// <param name="credentials">Whether the profile includes a key.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task ConnectionIsRejectedBeforeUsingTheWalletOrNetwork(bool credentials)
	{
		await using var server = new HistoryHttpServer(() => "{}", CancellationToken);
		using var adapter = new DriftMessageAdapter(new IncrementalIdGenerator())
		{
			PrivateKey = credentials ? "sample-key".Secure() : null,
			DataApiEndpoint = server.Address.ToString(),
			DlobEndpoint = server.Address.ToString(),
			DataSocketEndpoint = "ws://127.0.0.1:1",
			DlobSocketEndpoint = "ws://127.0.0.1:1",
		};
		var replies = new List<Message>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			replies.Add(message);
			return default;
		};

		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		AreEqual(0, server.RequestTimes.Count);
		var error = replies.OfType<ConnectMessage>().Single().Error;
		IsTrue(error is ValidationException);
		IsTrue(error.Message.Contains(LocalizedStrings.Archives));
		IsFalse(error.Message.Contains("sample-key"));
	}

	/// <summary>Rejects even a direct order message sent without checking the adapter capabilities.</summary>
	[TestMethod]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task DirectTradingRequestsAreRejected()
	{
		using var adapter = new DriftMessageAdapter(new IncrementalIdGenerator());
		var replies = new List<ExecutionMessage>();
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is ExecutionMessage reply)
				replies.Add(reply);

			return default;
		};

		foreach (var request in new OrderMessage[] { new OrderRegisterMessage(), new OrderReplaceMessage(), new OrderCancelMessage(), new OrderGroupCancelMessage() })
		{
			request.TransactionId = adapter.TransactionIdGenerator.GetNextId();
			request.SecurityId = new() { SecurityCode = "SOL-PERP", BoardCode = BoardCodes.Drift };
			await adapter.SendInMessageAsync(request, CancellationToken);
			var reply = replies.Single();
			AreEqual(request.TransactionId, reply.OriginalTransactionId);
			AreEqual(OrderStates.Failed, reply.OrderState);
			IsTrue(reply.Error is NotSupportedException);
			AreEqual(LocalizedStrings.TradingDisabled, reply.Error.Message);
			replies.Clear();
		}
	}
}
