namespace StockSharp.Connectors.Tests;

using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.cTrader.Native.Model;
using StockSharp.Upstox.Native.Protocol;

[TestClass]
public class FeedProtocolTests : HistoryTestBase
{
	[TestMethod]
	public void UpstoxIndicativePriceIsNotDiscarded()
	{
		// LTPC field 5 is a DoubleValue containing 12.5.
		var quote = LTPC.Parser.ParseFrom(new byte[] { 0x2a, 9, 9, 0, 0, 0, 0, 0, 0, 0x29, 0x40 });
		var price = LTPC.Descriptor.FindFieldByNumber(5);
		IsNotNull(price);
		AreEqual(12.5, (double)price.Accessor.GetValue(quote));
		AreEqual("casMarketStatus", MarketInfo.Descriptor.FindFieldByNumber(2).Name);
	}

	[TestMethod]
	public void CTraderDecodesPnLChangeEvent()
	{
		var type = OpenApiMessagesReflection.Descriptor.MessageTypes.SingleOrDefault(m => m.Name == "ProtoOAv1PnLChangeEvent");
		IsNotNull(type);
		var message = type.Parser.ParseFrom(new byte[] { 0x10, 42, 0x18, 110, 0x20, 100, 0x28, 2 });
		AreEqual(42L, (long)type.FindFieldByNumber(2).Accessor.GetValue(message));
		AreEqual(110L, (long)type.FindFieldByNumber(3).Accessor.GetValue(message));
		AreEqual(100L, (long)type.FindFieldByNumber(4).Accessor.GetValue(message));
		AreEqual(2u, (uint)type.FindFieldByNumber(5).Accessor.GetValue(message));
	}

	[TestMethod]
	public void CqgSupportsSymbolBrowsingProtocol()
	{
		AreEqual(303, (int)global::WebAPI2.ProtocolVersionMinor.ProtocolVersionMinor);
	}
}
