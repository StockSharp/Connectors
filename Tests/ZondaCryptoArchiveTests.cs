namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Localization;
using StockSharp.Messages;
using StockSharp.ZondaCrypto;

using DataType = StockSharp.Messages.DataType;

/// <summary>Checks archive identification and protection of stored ZondaCrypto profiles.</summary>
[TestClass]
public class ZondaCryptoArchiveTests : BaseTestClass
{
	/// <summary>Checks the archived status shown in the connection selector.</summary>
	[TestMethod]
	public void DisplayIdentifiesTheArchivedConnection()
	{
		var attributes = TypeDescriptor.GetAttributes(typeof(ZondaCryptoMessageAdapter));
		var display = (DisplayAttribute)attributes[typeof(DisplayAttribute)];
		AreEqual(LocalizedStrings.ZondaCrypto, display.GetName());
		AreEqual(LocalizedStrings.Archives, display.GetDescription());
	}

	/// <summary>Checks the stored adapter ID, board, storage name and recorded data types after migration.</summary>
	[TestMethod]
	public async Task HistoricalIdentityAndDataTypesSurviveLoadingALegacyTradingProfile()
	{
		using var legacy = new ZondaCryptoMessageAdapter(new IncrementalIdGenerator());
		legacy.AddTransactionalSupport();
		IsTrue(legacy.IsTransactional());

		using var restored = new ZondaCryptoMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(legacy, restored, CancellationToken);
		AreEqual(legacy.Id, restored.Id);
		AreEqual("ZondaCrypto", restored.StorageName);
		AreEqual("ZONDA", restored.AssociatedBoards.Single());
		IsTrue(restored.Categories.HasFlag(MessageAdapterCategories.History));
		var types = new List<DataType>();
		await foreach (var type in restored.GetSupportedMarketDataTypesAsync(default, null, null).WithCancellation(CancellationToken))
			types.Add(type);

		foreach (var expected in new[] { DataType.Level1, DataType.Ticks, DataType.MarketDepth })
			IsTrue(types.Contains(expected));

		IsFalse(restored.Categories.HasFlag(MessageAdapterCategories.RealTime));
		IsFalse(restored.Categories.HasFlag(MessageAdapterCategories.Transactions));
		IsFalse(restored.IsTransactional());
	}

	/// <summary>Checks that the adapter rejects live connections before opening a network client.</summary>
	/// <param name="credentials">Whether the stored profile includes API credentials.</param>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task LiveConnectionStopsBeforeCreatingAClient(bool credentials)
	{
		await using var server = new HistoryHttpServer(() => "{}", CancellationToken);
		using var adapter = new ZondaCryptoMessageAdapter(new IncrementalIdGenerator())
		{
			RestEndpoint = server.Address.ToString(),
			WebSocketEndpoint = "ws://127.0.0.1:1",
			Key = credentials ? "sample-key".Secure() : null,
			Secret = credentials ? "sample-secret".Secure() : null,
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
		IsTrue(error.Message.Contains("archived", StringComparison.OrdinalIgnoreCase));
		IsFalse(error.Message.Contains("sample-"));
		IsFalse(adapter.IsTransactional());
	}
}
