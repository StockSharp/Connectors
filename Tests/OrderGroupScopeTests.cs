namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Configuration;
using StockSharp.Messages;
using StockSharp.Tinkoff;
using StockSharp.Tinkoff.Native;

[TestClass]
[CLSCompliant(false)]
public class OrderGroupScopeTests : HistoryTestBase
{
	private static async Task AssertRejected(Type adapterType, OrderGroupCancelMessage message)
	{
		// Exercise the real handler before a session exists. No socket or account is required.
		using var adapter = (MessageAdapter)Activator.CreateInstance(adapterType, new IncrementalIdGenerator());
		var cancel = adapterType.GetMethod("CancelOrderGroupAsync", BindingFlags.Instance | BindingFlags.NonPublic)
			.CreateDelegate<Func<OrderGroupCancelMessage, CancellationToken, ValueTask>>(adapter);
		await ThrowsAsync<NotSupportedException>(async () => await cancel(message, CancellationToken.None));
	}

	[TestMethod]
	[DataRow(typeof(global::StockSharp.InteractiveBrokers.InteractiveBrokersMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Alpaca.AlpacaMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Bitfinex.BitfinexMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Deribit.DeribitMessageAdapter))]
	[DataRow(typeof(global::StockSharp.LMAX.LmaxMessageAdapter))]
	[DataRow(typeof(global::StockSharp.DXtrade.DXtradeMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Bitget.BitgetMessageAdapter))]
	[DataRow(typeof(global::StockSharp.BingX.BingXMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Bitmart.BitmartMessageAdapter))]
	[DataRow(typeof(global::StockSharp.GateIO.GateIOMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Mexc.MexcMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Kucoin.KucoinMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Poloniex.PoloniexMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Huobi.HuobiMessageAdapter))]
	public async Task ClosingPositionsMustNotSendCancelOrders(Type adapterType)
	{
		await AssertRejected(adapterType, new() { Mode = OrderGroupCancelModes.ClosePositions });
		await AssertRejected(adapterType, new() { Mode = OrderGroupCancelModes.CancelOrders | OrderGroupCancelModes.ClosePositions });
	}

	[TestMethod]
	[DataRow(typeof(global::StockSharp.InteractiveBrokers.InteractiveBrokersMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Alpaca.AlpacaMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Bitfinex.BitfinexMessageAdapter))]
	[DataRow(typeof(global::StockSharp.Deribit.DeribitMessageAdapter))]
	[DataRow(typeof(global::StockSharp.LMAX.LmaxMessageAdapter))]
	[DataRow(typeof(global::StockSharp.DXtrade.DXtradeMessageAdapter))]
	public async Task GlobalCancelRejectsNarrowFilters(Type adapterType)
	{
		await AssertRejected(adapterType, new() { SecurityId = new() { SecurityCode = "SBER", BoardCode = "TQBR" } });
		await AssertRejected(adapterType, new() { Side = Sides.Sell });
		await AssertRejected(adapterType, new() { IsStop = false });
		await AssertRejected(adapterType, new() { IsStop = true });
	}

	[TestMethod]
	public void TinkoffStopLossDoesNotActivateTakeProfit()
	{
		var condition = new TinkoffOrderCondition();
		((IStopLossOrderCondition)condition).ActivationPrice = 103m;
		AreEqual(103m, condition.TriggerPrice);
		IsNull(((ITakeProfitOrderCondition)condition).ActivationPrice);

		((ITakeProfitOrderCondition)condition).ActivationPrice = 127m;
		AreEqual(127m, condition.TriggerPrice);
		IsNull(((IStopLossOrderCondition)condition).ActivationPrice);
	}

	[TestMethod]
	public void TinkoffStopRequestsCarryTheAccountAndOrderKind()
	{
		var condition = new TinkoffOrderCondition { TriggerPrice = 103m };
		var message = new OrderRegisterMessage
		{
			PortfolioName = "account-A",
			SecurityId = new() { Native = "security-A" },
			Side = Sides.Sell,
			Volume = 1,
			Condition = condition,
		};

		var stop = TinkoffMessageAdapter.CreateStopOrder(message, "request-A");
		AreEqual(StopOrderType.StopLoss, stop.StopOrderType);
		AreEqual(ExchangeOrderType.Market, stop.ExchangeOrderType);
		AreEqual(103L, stop.StopPrice.Units);
		AreEqual("account-A", stop.AccountId);

		condition.Price = 102m;
		stop = TinkoffMessageAdapter.CreateStopOrder(message, "request-B");
		AreEqual(StopOrderType.StopLimit, stop.StopOrderType);
		AreEqual(102L, stop.Price.Units);
		AreEqual(ExchangeOrderType.Limit, stop.ExchangeOrderType);

		((ITakeProfitOrderCondition)condition).ActivationPrice = 125m;
		stop = TinkoffMessageAdapter.CreateStopOrder(message, "request-C");
		AreEqual(StopOrderType.TakeProfit, stop.StopOrderType);
		AreEqual(125L, stop.StopPrice.Units);
		var cancel = TinkoffMessageAdapter.CreateStopCancellation("account-A", "stop-A");
		AreEqual("account-A", cancel.AccountId);
		AreEqual("stop-A", cancel.StopOrderId);
	}

	[TestMethod]
	public void GroupScopePreservesOrderKindsAndRejectsConflicts()
	{
		var msg = new OrderGroupCancelMessage();
		IsNull(msg.ValidateScope().IsStop);
		msg.IsStop = false;
		AreEqual(false, msg.ValidateScope(stop: true).IsStop);
		msg.IsStop = true;
		AreEqual(true, msg.ValidateScope(stop: true).IsStop);
		msg.OrderType = OrderTypes.Limit;
		Throws<NotSupportedException>(() => msg.ValidateScope(stop: true));
		msg.IsStop = null;
		AreEqual(false, msg.ValidateScope(stop: true).IsStop);
		msg.OrderType = OrderTypes.Conditional;
		AreEqual(true, msg.ValidateScope(stop: true).IsStop);
	}

	[TestMethod]
	public void TinkoffGroupRequestPreservesAccountInstrumentAndDirection()
	{
		var message = new OrderGroupCancelMessage
		{
			PortfolioName = "account-A",
			SecurityId = new() { Native = "security-A" },
			Side = Sides.Sell,
		};
		var request = TinkoffMessageAdapter.CreateGroupCancellation(message, "account-A");
		AreEqual("account-A", request.AccountId);
		AreEqual(1, request.InstrumentIds.Count);
		AreEqual("security-A", request.InstrumentIds[0]);
		AreEqual(OrderDirection.Sell, request.Direction);
		IsTrue(Guid.TryParse(request.IdempotencyKey, out _));

		message.SecurityId = new() { SecurityCode = "MISSING" };
		Throws<ArgumentException>(() => TinkoffMessageAdapter.CreateGroupCancellation(message, "account-A"));
	}

	[TestMethod]
	public void TinkoffClosesInLotsAndRejectsAnUnrepresentablePosition()
	{
		var sell = TinkoffMessageAdapter.CreateClosingOrder("account-A", "security-A", Sides.Sell, 100m, 10);
		AreEqual(10L, sell.Quantity);
		AreEqual(OrderDirection.Sell, sell.Direction);
		AreEqual("security-A", sell.InstrumentId);

		var buy = TinkoffMessageAdapter.CreateClosingOrder("account-A", "security-B", Sides.Buy, 3m, 1);
		AreEqual(3L, buy.Quantity);
		AreEqual(OrderDirection.Buy, buy.Direction);
		Throws<ArgumentOutOfRangeException>(() => TinkoffMessageAdapter.CreateClosingOrder("A", "B", Sides.Sell, 15m, 10));
		Throws<ArgumentOutOfRangeException>(() => TinkoffMessageAdapter.CreateClosingOrder("A", "B", Sides.Sell, 1m, 0));
	}

	[TestMethod]
	public void TinkoffDoesNotRoundOrTruncateOrderLots()
	{
		var order = new OrderRegisterMessage
		{
			PortfolioName = "account-A",
			SecurityId = new() { Native = "security-A" },
			Side = Sides.Sell,
			OrderType = OrderTypes.Limit,
			Price = 100m,
			Condition = new TinkoffOrderCondition { TriggerPrice = 100m },
		};
		var replace = new OrderReplaceMessage
		{
			OldOrderStringId = "order-A",
			PortfolioName = order.PortfolioName,
			Price = order.Price,
		};

		foreach (var invalid in new[] { -1m, 0m, 0.5m, 1.75m, (decimal)long.MaxValue + 1 })
		{
			order.Volume = replace.Volume = invalid;
			Throws<ArgumentOutOfRangeException>(() => TinkoffMessageAdapter.CreatePostOrder(order, "request"));
			Throws<ArgumentOutOfRangeException>(() => TinkoffMessageAdapter.CreateStopOrder(order, "request"));
			Throws<ArgumentOutOfRangeException>(() => TinkoffMessageAdapter.CreateReplacement(replace));
		}

		order.Volume = replace.Volume = 2m;
		AreEqual(2L, TinkoffMessageAdapter.CreatePostOrder(order, "request").Quantity);
		AreEqual(2L, TinkoffMessageAdapter.CreateStopOrder(order, "request").Quantity);
		AreEqual(2L, TinkoffMessageAdapter.CreateReplacement(replace).Quantity);
	}

	[TestMethod]
	public void TinkoffTrailingParametersAndOrderComment()
	{
		var message = new OrderRegisterMessage
		{
			PortfolioName = "account-A",
			SecurityId = new() { Native = "security-A" },
			Side = Sides.Sell,
			Volume = 2,
			Comment = "source note",
			OrderType = OrderTypes.Limit,
			Price = 100m,
		};
		var regular = TinkoffMessageAdapter.CreatePostOrder(message, Guid.NewGuid().ToString());
		AreEqual("source note", regular.ClientInfo);
		message.OrderType = OrderTypes.Conditional;
		message.Price = 0;
		message.Condition = new TinkoffOrderCondition
		{
			TriggerPrice = 120m,
			IsTrailing = true,
			InstantExecution = true,
			TrailingIndent = 2m,
			TrailingSpread = 1m,
			IsIndentPercent = true,
		};
		var stop = TinkoffMessageAdapter.CreateStopOrder(message, "request");
		AreEqual(StopOrderType.TakeProfit, stop.StopOrderType);
		AreEqual(TakeProfitType.Trailing, stop.TakeProfitType);
		AreEqual(true, stop.InstantExecution);
		AreEqual(2L, stop.TrailingData.Indent.Units);
		AreEqual(1L, stop.TrailingData.Spread.Units);
		AreEqual(TrailingValueType.TrailingValueRelative, stop.TrailingData.IndentType);
		AreEqual(TrailingValueType.TrailingValueAbsolute, stop.TrailingData.SpreadType);
	}

	[TestMethod]
	public async Task PartialSecurityIdAndUnsupportedAccountNeverBroadenACancellation()
	{
		await AssertRejected(typeof(global::StockSharp.Poloniex.PoloniexMessageAdapter),
			new() { SecurityId = new() { BoardCode = "POLONIEX" } });
		await AssertRejected(typeof(global::StockSharp.Huobi.HuobiMessageAdapter),
			new() { PortfolioName = "unrelated" });
	}

	public static IEnumerable<object[]> GroupHandlers()
	{
		var types = AppContext.BaseDirectory.FindAdapters(null)
			.Where(t => typeof(MessageAdapter).IsAssignableFrom(t) &&
				t.GetMethod("CancelOrderGroupAsync", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null)
			.OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();

		if (!types.Contains(typeof(TinkoffMessageAdapter)) || !types.Contains(typeof(global::StockSharp.BitStamp.BitStampMessageAdapter)))
			throw new InvalidOperationException("The connector catalog is incomplete.");

		return types.Select(t => new object[] { t });
	}

	[TestMethod]
	[DynamicData(nameof(GroupHandlers))]
	public async Task DisconnectedHandlersRejectUnrepresentableGroupScopes(Type adapterType)
	{
		await AssertRejected(adapterType, new() { Mode = 0 });
		await AssertRejected(adapterType, new() { Mode = (OrderGroupCancelModes)8 });
		await AssertRejected(adapterType, new() { StrategyId = "test-strategy" });
		await AssertRejected(adapterType, new() { SecurityId = new() { Isin = "US0378331005" } });
		await AssertRejected(adapterType, new() { IsStop = true, OrderType = OrderTypes.Limit });
	}

	[TestMethod]
	public void UnresolvedExternalIdentifiersAreNotGlobal()
	{
		var group = new OrderGroupCancelMessage { SecurityId = new() { Isin = "US0378331005" } };
		Throws<NotSupportedException>(() => group.ValidateScope(security: true));
		group.SecurityId = new() { InteractiveBrokers = 123 };
		Throws<NotSupportedException>(() => group.ValidateScope(nativeSecurity: true));
		group.SecurityId = new() { Plaza = "TEST" };
		Throws<NotSupportedException>(() => group.ValidateScope());
		group.SecurityId = new() { Native = "" };
		Throws<NotSupportedException>(() => group.ValidateScope(nativeSecurity: true));
		group.SecurityId = default;
		group.Side = (Sides)99;
		Throws<NotSupportedException>(() => group.ValidateScope(side: true));
	}

	[TestMethod]
	public void UndefinedOrderAndSecurityTypesMustNotBecomeBroaderFilters()
	{
		var group = new OrderGroupCancelMessage { OrderType = (OrderTypes)99 };
		Throws<NotSupportedException>(() => group.ValidateScope(stop: true));
		group.OrderType = null;
		group.SecurityType = (SecurityTypes)999;
		Throws<NotSupportedException>(() => group.ValidateScope(securityTypes: true));
		group.SecurityType = null;
		group.SecurityTypes = [SecurityTypes.Stock, (SecurityTypes)999];
		Throws<NotSupportedException>(() => group.ValidateScope(securityTypes: true));
	}

	[TestMethod]
	public void NormalizationPreservesFiltersWithoutChangingTheCaller()
	{
		var original = new OrderGroupCancelMessage
		{
			TransactionId = 12,
			PortfolioName = "spot-A",
			SecurityType = SecurityTypes.CryptoCurrency,
			OrderType = OrderTypes.Conditional,
			Side = Sides.Sell,
		};
		var normalized = original.ValidateScope(portfolio: true, securityTypes: true, stop: true, side: true);
		AreEqual(true, normalized.IsStop);
		AreEqual(SecurityTypes.CryptoCurrency, normalized.SecurityTypes.Single());
		AreEqual(12L, normalized.TransactionId);
		AreEqual(Sides.Sell, normalized.Side);
		normalized.ValidatePortfolio("SPOT-A");
		Throws<NotSupportedException>(() => normalized.ValidatePortfolio("spot-B"));
		IsNull(original.IsStop);
		IsNull(original.SecurityTypes);

		original.SecurityTypes = [SecurityTypes.Future];
		Throws<NotSupportedException>(() => original.ValidateScope(portfolio: true, securityTypes: true, stop: true, side: true));
	}

	[TestMethod]
	[Timeout(15000, CooperativeCancellation = true)]
	public async Task BitexbookCancelsOnlyMatchingVenueOrderIds()
	{
		var next = 40;
		await using var server = new HistoryHttpServer(() =>
			"{\"success\":1,\"return\":{\"order_id\":" + (++next) + "}}", CancellationToken);

		using var adapter = new Bitexbook.BitexbookMessageAdapter(new IncrementalIdGenerator());
		var flags = BindingFlags.Instance | BindingFlags.NonPublic;
		var field = adapter.GetType().GetField("_httpClient", flags);
		using var client = (IDisposable)Activator.CreateInstance(field.FieldType,
			server.Address.AbsoluteUri, "test-key".Secure(), "test-secret".Secure());
		field.SetValue(adapter, client);
		var register = adapter.GetType().GetMethod("RegisterOrderAsync", flags)
			.CreateDelegate<Func<OrderRegisterMessage, CancellationToken, ValueTask>>(adapter);
		var cancel = adapter.GetType().GetMethod("CancelOrderGroupAsync", flags)
			.CreateDelegate<Func<OrderGroupCancelMessage, CancellationToken, ValueTask>>(adapter);
		var btc = new SecurityId { SecurityCode = "BTC/USDT", BoardCode = BoardCodes.Bitexbook };
		var eth = new SecurityId { SecurityCode = "ETH/USDT", BoardCode = BoardCodes.Bitexbook };
		foreach (var (id, side) in new[] { (btc, Sides.Buy), (btc, Sides.Sell), (eth, Sides.Sell) })
			await register(new()
			{
				OrderType = OrderTypes.Limit,
				TransactionId = adapter.TransactionIdGenerator.GetNextId(),
				SecurityId = id,
				Side = side,
				Volume = 1,
				Price = 2,
			}, CancellationToken);

		var group = new OrderGroupCancelMessage { TransactionId = 801, SecurityId = btc, Side = Sides.Sell };
		await cancel(group, CancellationToken);
		AreEqual(4, server.RequestTimes.Count);
		IsTrue(server.RequestTarget.EndsWith("/cancel_order.do", StringComparison.Ordinal));
		IsTrue(server.RequestBody.Contains("order_id=42", StringComparison.Ordinal));
		IsTrue(server.RequestBody.Contains("symbol=btc_usdt", StringComparison.Ordinal));

		await cancel(group, CancellationToken);
		AreEqual(4, server.RequestTimes.Count);
		group.Mode = OrderGroupCancelModes.ClosePositions;
		await ThrowsAsync<NotSupportedException>(async () => await cancel(group, CancellationToken));
		AreEqual(4, server.RequestTimes.Count);
	}
}
