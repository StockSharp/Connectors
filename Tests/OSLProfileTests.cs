namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.OSL;

/// <summary>Checks OSL identity and isolation of credentials between venues.</summary>
[TestClass]
public class OSLProfileTests : BaseTestClass
{
	/// <summary>ProTrade uses the existing OSL package, board and storage name.</summary>
	[TestMethod]
	public void ProTradeUsesOriginalAdapter()
	{
		using var adapter = new OSLMessageAdapter(new IncrementalIdGenerator());
		var assembly = adapter.GetType().Assembly;
		AreEqual("StockSharp.OSL", assembly.GetName().Name);
		AreEqual("2EA6B665-073B-4A53-A24A-E471B32E8915", assembly.GetCustomAttribute<GuidAttribute>().Value);
		AreEqual("OSL", adapter.StorageName);
		AreEqual("OSL", adapter.AssociatedBoards.Single());
		AreEqual("5,15", string.Join(",", adapter.SupportedOrderBookDepths));
		IsFalse(adapter is IPassphraseAdapter);
		IsTrue(adapter.IsMessageSupported(MessageTypes.OrderRegister));
		IsTrue(adapter.IsMessageSupported(MessageTypes.OrderCancel));
		IsFalse(adapter.IsMessageSupported(MessageTypes.OrderGroupCancel));
	}

	/// <summary>A saved Global profile must not authorize requests to another venue.</summary>
	[TestMethod]
	public async Task GlobalCredentialsAreNotUsedForProTrade()
	{
		using var source = new OSLMessageAdapter(new IncrementalIdGenerator());
		source.SupportedInMessages = [.. source.SupportedInMessages.Append(MessageTypes.OrderGroupCancel).Distinct()];
		var profile = await source.SaveAsync(CancellationToken);
		profile.Set("RestEndpoint", "https://api.osl.com")
			.Set("Key", "global-key".Secure())
			.Set("Secret", "global-secret".Secure())
			.Set("Passphrase", "global-phrase".Secure());

		using var restored = new OSLMessageAdapter(new IncrementalIdGenerator());
		await restored.LoadAsync(profile, CancellationToken);
		AreEqual(source.Id, restored.Id);
		IsTrue(restored.Key.IsEmpty());
		IsTrue(restored.Secret.IsEmpty());
		IsFalse(restored.IsMessageSupported(MessageTypes.OrderGroupCancel));
		IsFalse(restored.IsMessageSupported(MessageTypes.OrderReplace));
	}

	/// <summary>ProTrade credentials and connection settings survive a profile round trip.</summary>
	[TestMethod]
	public async Task ProTradeProfileRestoresOnlyItsOwnCredentials()
	{
		using var source = new OSLMessageAdapter(new IncrementalIdGenerator())
		{
			Key = "sample-key".Secure(),
			Secret = "AQID".Secure(),
			IsProfessional = true,
			HeartbeatInterval = TimeSpan.FromSeconds(4),
		};
		using var restored = new OSLMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(source, restored, CancellationToken);
		AreEqual(source.Id, restored.Id);
		AreEqual(source.HeartbeatInterval, restored.HeartbeatInterval);
		IsTrue(restored.IsProfessional);
		IsTrue(restored.Key.UnSecure() == source.Key.UnSecure());
		IsTrue(restored.Secret.UnSecure() == source.Secret.UnSecure());
	}
}
