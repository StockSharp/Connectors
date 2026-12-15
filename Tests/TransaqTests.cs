namespace StockSharp.Connectors.Tests;

using System;
using System.Linq;

using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Transaq;
using StockSharp.Transaq.Native;
using StockSharp.Transaq.Native.Responses;

[TestClass]
public class TransaqTests : BaseTestClass
{
	private static PositionChangeMessage Money(string fields)
	{
		var response = (PositionsResponse)XmlSerializeHelper.Deserialize(
			$"<positions><money_position><client>test</client><register>T0</register><currency>RURC</currency>{fields}</money_position></positions>", out _);
		return TransaqMessageAdapter.ToMoneyPosition(response.MoneyPositions.Single(), DateTime.UtcNow, error => throw error);
	}

	[TestMethod]
	public void MoneyIncludesBothRegularAndConditionalBuyReservations()
	{
		var position = Money("<ordbuy>12.75</ordbuy><ordbuycond>3.5</ordbuycond>");
		AreEqual(16.25m, position.Changes[PositionChangeTypes.BlockedValue]);
		AreEqual(3.5m, Money("<ordbuycond>3.5</ordbuycond>").Changes[PositionChangeTypes.BlockedValue]);
	}

	[TestMethod]
	public void MoneyExplicitlyClearsReleasedReservations()
	{
		var position = Money("<ordbuy>0</ordbuy><ordbuycond>0</ordbuycond>");
		AreEqual(0m, position.Changes[PositionChangeTypes.BlockedValue]);
		IsFalse(Money(string.Empty).Changes.ContainsKey(PositionChangeTypes.BlockedValue));
	}

	[TestMethod]
	public void WholeQuantitiesPreserveTheVisibleAndHiddenSplit()
	{
		var order = new OrderRegisterMessage { Volume = 25m, VisibleVolume = 10m };
		AreEqual(25, order.Volume.ToTransaqQuantity());
		AreEqual(15, order.GetHiddenQuantity());
		order.VisibleVolume = null;
		AreEqual(0, order.GetHiddenQuantity());
	}

	[TestMethod]
	public void FractionalOrOutOfRangeQuantitiesAreNotRounded()
	{
		Throws<ArgumentOutOfRangeException>(() => 1.75m.ToTransaqQuantity());
		Throws<ArgumentOutOfRangeException>(() => 0.25m.ToTransaqQuantity());
		Throws<ArgumentOutOfRangeException>(() => ((decimal)int.MaxValue + 1).ToTransaqQuantity());
		Throws<ArgumentOutOfRangeException>(() => new OrderRegisterMessage { Volume = 3m, VisibleVolume = 1.5m }.GetHiddenQuantity());
		Throws<ArgumentOutOfRangeException>(() => new OrderRegisterMessage { Volume = 3m, VisibleVolume = 4m }.GetHiddenQuantity());
	}
}
