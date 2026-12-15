namespace StockSharp.Connectors.Tests;

using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Bloomberg;
using StockSharp.Messages;
using StockSharp.Moomoo;

[TestClass]
public class AdapterSettingsTests : BaseTestClass
{
	internal static async Task RestoreFromJsonAsync(IMessageAdapter source, IMessageAdapter restored, CancellationToken cancellationToken)
	{
		var serializer = JsonSerializer<SettingsStorage>.CreateDefault();
		using var buffer = new MemoryStream();
		await serializer.SerializeAsync(await source.SaveAsync(cancellationToken), buffer, cancellationToken);
		buffer.Position = 0;
		await restored.LoadAsync(await serializer.DeserializeAsync(buffer, cancellationToken), cancellationToken);
	}

	[TestMethod]
	public async Task MoomooRestoresCustomOpenDEndpoint()
	{
		using var source = new MoomooMessageAdapter(new IncrementalIdGenerator())
		{
			Address = new IPEndPoint(IPAddress.Loopback, 11112),
			IsDemo = false,
		};
		using var restored = new MoomooMessageAdapter(new IncrementalIdGenerator());
		await RestoreFromJsonAsync(source, restored, CancellationToken);
		AreEqual(source.Address, restored.Address);
		AreEqual(source.IsDemo, restored.IsDemo);
	}

	[TestMethod]
	public async Task BloombergRestoresDnsAndIpEndpoints()
	{
		foreach (var endpoint in new EndPoint[] { new DnsEndPoint("feed.test", 8194), new IPEndPoint(IPAddress.Loopback, 8195) })
		{
			using var source = new BloombergMessageAdapter(new IncrementalIdGenerator())
			{
				ServerAddress = endpoint,
				IsEmsxEnabled = true,
				Broker = "test",
			};

			using var restored = new BloombergMessageAdapter(new IncrementalIdGenerator());
			await RestoreFromJsonAsync(source, restored, CancellationToken);
			AreEqual(endpoint, restored.ServerAddress);
			AreEqual(source.IsEmsxEnabled, restored.IsEmsxEnabled);
			AreEqual(source.Broker, restored.Broker);
		}
	}
}
