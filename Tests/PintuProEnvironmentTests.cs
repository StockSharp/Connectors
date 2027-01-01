namespace StockSharp.Connectors.Tests;

using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.PintuPro;

/// <summary>Checks Pintu Pro environment selection and credential separation.</summary>
[TestClass]
public class PintuProEnvironmentTests : BaseTestClass
{
	private const string _demoRest = "https://api.uat.pintupro.com";
	private const string _demoSocket = "wss://stream.uat.pintupro.com";
	private const string _productionRest = "https://api.pintu.pro";
	private const string _productionSocket = "wss://stream.pintu.pro";
	private const string _liveRest = "https://api.example.invalid";
	private const string _liveSocket = "wss://stream.example.invalid";

	private static bool IsValid(PintuProMessageAdapter adapter)
		=> Validator.TryValidateObject(adapter, new(adapter), [], true);

	/// <summary>Checks both directions of the switch and validation of incomplete profiles.</summary>
	[TestMethod]
	public void ModeSwitchDoesNotCarryEndpointsOrCredentialsAcrossEnvironments()
	{
		using var adapter = new PintuProMessageAdapter(new IncrementalIdGenerator());
		var mode = (IDemoAdapter)adapter;
		IsTrue(mode.IsDemo);
		AreEqual(_demoRest, adapter.RestEndpoint);
		AreEqual(_demoSocket, adapter.WebSocketEndpoint);
		IsTrue(IsValid(adapter));
		adapter.Key = "demo".Secure();
		IsFalse(IsValid(adapter));
		adapter.Secret = "demo-secret".Secure();
		IsTrue(IsValid(adapter));

		mode.IsDemo = false;
		IsTrue(adapter.Key.IsEmpty());
		IsTrue(adapter.Secret.IsEmpty());
		AreEqual(_productionRest, adapter.RestEndpoint);
		AreEqual(_productionSocket, adapter.WebSocketEndpoint);
		IsTrue(IsValid(adapter));
		adapter.RestEndpoint = adapter.WebSocketEndpoint = null;
		IsFalse(IsValid(adapter));
		adapter.RestEndpoint = _liveRest;
		IsFalse(IsValid(adapter));
		adapter.WebSocketEndpoint = _liveSocket;
		IsTrue(IsValid(adapter));
		adapter.Key = "live".Secure();
		adapter.Secret = "live-secret".Secure();
		mode.IsDemo = true;
		AreEqual(_demoRest, adapter.RestEndpoint);
		AreEqual(_demoSocket, adapter.WebSocketEndpoint);
		IsTrue(adapter.Key.IsEmpty());
		IsTrue(adapter.Secret.IsEmpty());
	}

	/// <summary>Checks that unsafe or mismatched live endpoints fail validation.</summary>
	/// <param name="rest">REST endpoint under test.</param>
	/// <param name="socket">WebSocket endpoint under test.</param>
	[TestMethod]
	[DataRow(_demoRest, _productionSocket)]
	[DataRow(_productionRest, _demoSocket)]
	[DataRow(_productionRest, _liveSocket)]
	[DataRow(_liveRest, _productionSocket)]
	[DataRow(_demoRest, _liveSocket)]
	[DataRow(_liveRest, _demoSocket)]
	[DataRow("https://API.UAT.PINTUPRO.COM.:443", _liveSocket)]
	[DataRow("http://api.example.invalid", _liveSocket)]
	[DataRow(_liveRest, "ws://stream.example.invalid")]
	[DataRow("https://user@api.example.invalid", _liveSocket)]
	[DataRow(_liveRest, "wss://stream.example.invalid/?key=example")]
	[DataRow("https://api.example.invalid/#test", _liveSocket)]
	[CLSCompliant(false)]
	public void LiveRejectsMixedOrUnsafePairs(string rest, string socket)
	{
		using var adapter = new PintuProMessageAdapter(new IncrementalIdGenerator());
		((IDemoAdapter)adapter).IsDemo = false;
		adapter.RestEndpoint = rest;
		adapter.WebSocketEndpoint = socket;
		IsFalse(IsValid(adapter));
	}

	/// <summary>Checks that the production endpoint pair survives saving and loading.</summary>
	[TestMethod]
	public async Task ProductionUsesBothPublishedAddressesAfterReload()
	{
		using var source = new PintuProMessageAdapter(new IncrementalIdGenerator()) { IsDemo = false };
		using var restored = new PintuProMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(source, restored, CancellationToken);
		IsFalse(restored.IsDemo);
		AreEqual(_productionRest, restored.RestEndpoint);
		AreEqual(_productionSocket, restored.WebSocketEndpoint);
		IsTrue(IsValid(restored));
		restored.IsDemo = true;
		restored.RestEndpoint = _productionRest;
		restored.WebSocketEndpoint = _productionSocket;
		IsFalse(IsValid(restored));
	}

	/// <summary>Checks that a custom live profile retains its endpoints and credentials.</summary>
	[TestMethod]
	public async Task ExplicitLiveConfigurationSurvivesJsonRoundTrip()
	{
		using var source = new PintuProMessageAdapter(new IncrementalIdGenerator());
		((IDemoAdapter)source).IsDemo = false;
		source.RestEndpoint = _liveRest;
		source.WebSocketEndpoint = _liveSocket;
		source.Key = "live".Secure();
		source.Secret = "live-secret".Secure();

		using var restored = new PintuProMessageAdapter(new IncrementalIdGenerator());
		await AdapterSettingsTests.RestoreFromJsonAsync(source, restored, CancellationToken);
		IsFalse(((IDemoAdapter)restored).IsDemo);
		AreEqual(_liveRest, restored.RestEndpoint);
		AreEqual(_liveSocket, restored.WebSocketEndpoint);
		AreEqual("live", restored.Key.UnSecure());
		AreEqual("live-secret", restored.Secret.UnSecure());
		IsTrue(IsValid(restored));
	}

	/// <summary>Verifies that a profile without an environment selection cannot connect to live endpoints.</summary>
	[TestMethod]
	public async Task LegacySettingsNeverSelectProductionImplicitly()
	{
		using var adapter = new PintuProMessageAdapter(new IncrementalIdGenerator());
		var settings = new SettingsStorage()
			.Set(nameof(adapter.RestEndpoint), "api.uat.pintupro.com/")
			.Set(nameof(adapter.WebSocketEndpoint), "stream.uat.pintupro.com/");
		await adapter.LoadAsync(settings, CancellationToken);
		IsTrue(((IDemoAdapter)adapter).IsDemo);
		IsTrue(IsValid(adapter));

		settings.Set(nameof(adapter.RestEndpoint), _liveRest)
			.Set(nameof(adapter.WebSocketEndpoint), _liveSocket);
		await adapter.LoadAsync(settings, CancellationToken);
		IsTrue(((IDemoAdapter)adapter).IsDemo);
		IsFalse(IsValid(adapter));

		settings.Set(nameof(IDemoAdapter.IsDemo), false)
			.Set(nameof(adapter.WebSocketEndpoint), string.Empty);
		await adapter.LoadAsync(settings, CancellationToken);
		IsTrue(adapter.WebSocketEndpoint.IsEmpty());
		IsFalse(IsValid(adapter));
	}
}
