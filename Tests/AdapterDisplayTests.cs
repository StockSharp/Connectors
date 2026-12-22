namespace StockSharp.Connectors.Tests;

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Bitmex;
using StockSharp.FinamTrade;
using StockSharp.Messages;

[TestClass]
public class AdapterDisplayTests : BaseTestClass
{
	[TestMethod]
	public async Task BitmexAppearsInTheCandleSourceFilter()
	{
		using IMessageAdapter adapter = new BitmexMessageAdapter(new IncrementalIdGenerator());
		var fiveMinutes = Messages.DataType.TimeFrame(TimeSpan.FromMinutes(5));
		var supportsFiveMinutes = false;
		await foreach (var type in adapter.GetSupportedMarketDataTypesAsync())
			supportsFiveMinutes |= type == fiveMinutes;

		IsTrue(supportsFiveMinutes);
		IsTrue(adapter.Categories.HasFlag(MessageAdapterCategories.Candles));
	}

	[TestMethod]
	public void FinamTradeSettingsResolveDisplayResources()
	{
		using var adapter = new FinamTradeMessageAdapter(new IncrementalIdGenerator());

		foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(adapter))
		{
			if (property.Attributes[typeof(DisplayAttribute)] is not DisplayAttribute display)
				continue;

			// The property grid resolves metadata before opening a connection.
			if (display.Name != null)
				IsFalse(string.IsNullOrWhiteSpace(display.GetName()), property.Name);
			if (display.GroupName != null)
				IsFalse(string.IsNullOrWhiteSpace(display.GetGroupName()), property.Name);
			if (display.Description != null)
				IsFalse(string.IsNullOrWhiteSpace(display.GetDescription()), property.Name);
		}
	}
}
