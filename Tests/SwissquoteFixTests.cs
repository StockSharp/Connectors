namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Fix;
using StockSharp.Fix.Dialects;
using StockSharp.Fix.Native;
using StockSharp.Localization;
using StockSharp.Messages;
using StockSharp.SwissquoteFix;

using DisplayAttribute = System.ComponentModel.DataAnnotations.DisplayAttribute;

/// <summary>Checks the Swissquote FX and CFD connection profile and the FIX messages it exchanges.</summary>
[TestClass]
public class SwissquoteFixTests : BaseTestClass
{
	private static SecurityId EurUsd => new() { SecurityCode = "EUR/USD", BoardCode = BoardCodes.SwSq };

	/// <summary>Checks that the FIX profile has a distinct name and uses the localized Forex group.</summary>
	[TestMethod]
	public void DisplayIdentifiesTheFxAndCfdSession()
	{
		var attributes = TypeDescriptor.GetAttributes(typeof(SwissquoteFixMessageAdapter));
		var display = (DisplayAttribute)attributes[typeof(DisplayAttribute)];
		AreEqual("Swissquote FX/CFD FIX", display.GetName());
		AreEqual(LocalizedStrings.Forex, display.GetGroupName());
		AreEqual(LocalizedStrings.FixConnector, display.GetDescription());
	}

	/// <summary>Verifies session defaults, certificate checks and cloning of the bank profile.</summary>
	[TestMethod]
	public async Task ProfileRequiresBankEndpointCredentialsAndVerifiedTls()
	{
		using var adapter = new SwissquoteFixMessageAdapter(new IncrementalIdGenerator());
		AreEqual(typeof(SwissQuoteFixDialect), adapter.Dialect);
		AreEqual(BoardCodes.SwSq, adapter.AssociatedBoards.Single());
		AreEqual(TimeSpan.FromSeconds(30), adapter.HeartbeatInterval);
		AreEqual(TimeSpan.FromSeconds(20), adapter.ReConnectionSettings.Interval);
		IsTrue(adapter.ValidateRemoteCertificates);
		IsTrue(adapter.CheckCertificateRevocation);
		IsTrue(adapter.SslProtocol.HasFlag(SslProtocols.Tls12));
		await ThrowsAsync<InvalidOperationException>(() => adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken).AsTask());
		adapter.Address = new DnsEndPoint("bank.invalid", 1234);
		adapter.SenderCompId = "client";
		adapter.TargetCompId = "bank";
		adapter.Login = "client";
		adapter.Password = "test".Secure();
		adapter.SslProtocol = SslProtocols.None;
		await ThrowsAsync<InvalidOperationException>(() => adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken).AsTask());
		adapter.SslProtocol = SslProtocols.Tls12;
		using var clone = (SwissquoteFixMessageAdapter)await adapter.CloneAsync(CancellationToken);
		AreEqual(adapter.Dialect, clone.Dialect);
		AreEqual(adapter.Address, clone.Address);
		AreEqual(adapter.Login, clone.Login);
	}

	private async Task<string> WriteAsync(Message message)
	{
		using var output = new MemoryStream();
		using IFixDialect dialect = new SwissQuoteFixDialect(new IncrementalIdGenerator())
		{
			Login = "client",
			SenderCompId = "CLIENT",
			TargetCompId = "BANK",
		};
		dialect.Init(new TextFixWriter(output, Encoding.UTF8), new TextFixReader(Stream.Null, Encoding.UTF8),
			new IPEndPoint(IPAddress.Loopback, 1));
		await dialect.SendInMessageAsync(message, CancellationToken);
		return Encoding.UTF8.GetString(output.ToArray()).Replace((char)1, '|');
	}

	private async Task<List<Message>> ReadAsync(string body)
	{
		using IFixDialect dialect = new SwissQuoteFixDialect(new IncrementalIdGenerator()) { Login = "client" };
		body = body.Insert(body.IndexOf('|'), "|49=BANK|56=CLIENT|34=1|52=20270101-11:00:00.000").Replace('|', (char)1);
		var frame = $"8=FIX.4.4\u00019={body.Length}\u0001{body}";
		frame += $"10={frame.Sum(c => (int)c) % 256:000}\u0001";
		using var input = new MemoryStream(Encoding.UTF8.GetBytes(frame));
		dialect.Init(new TextFixWriter(Stream.Null, Encoding.UTF8), new TextFixReader(input, Encoding.UTF8),
			new IPEndPoint(IPAddress.Loopback, 1));
		var messages = new List<Message>();
		await foreach (var message in dialect.ReadAsync(CancellationToken))
			messages.Add(message);
		return messages;
	}

	/// <summary>Checks that FIX snapshots and order reports retain the requesting transaction ID.</summary>
	[TestMethod]
	public async Task QuotesAndOutstandingOrdersRetainIdentifiers()
	{
		var quote = (await ReadAsync("35=W|262=5|55=EUR/USD|268=2|269=0|270=1.02|271=5000|269=1|270=1.03|271=2000|"))
			.OfType<Level1ChangeMessage>().Single();
		AreEqual(EurUsd, quote.SecurityId);
		AreEqual(5L, quote.OriginalTransactionId);
		AreEqual(1.02m, quote.Changes[Level1Fields.BestBidPrice]);
		AreEqual(1.03m, quote.Changes[Level1Fields.BestAskPrice]);

		var order = (await ReadAsync("35=8|11=2|17=1|54=1|15=EUR|38=5000|44=1.02|55=EUR/USD|60=20270101-11:00:00.000|37=1234|150=0|39=0|14=0|151=5000|6=0|40=2|584=7|911=1|"))
			.OfType<ExecutionMessage>().Single();
		AreEqual(7L, order.OriginalTransactionId);
		AreEqual(OrderStates.Active, order.OrderState);
	}

	/// <summary>Checks default time in force and rejection of unsupported order lifetimes.</summary>
	[TestMethod]
	public async Task SingleAccountOrderUsesFillOrKillForMarketAndQueueForLimit()
	{
		var order = new OrderRegisterMessage
		{
			TransactionId = 12, SecurityId = EurUsd, PortfolioName = "client",
			Side = Sides.Buy, Volume = 10000, OrderType = OrderTypes.Market,
		};
		var frame = await WriteAsync(order);
		IsTrue(frame.Contains("|35=D|"));
		IsTrue(frame.Contains("|40=1|59=4|"));
		IsFalse(frame.Contains("|44="));

		order.OrderType = OrderTypes.Limit;
		order.Price = 1.002m;
		IsTrue((await WriteAsync(order)).Contains("|40=2|44=1.002|59=1|"));
		order.TimeInForce = TimeInForce.CancelBalance;
		await ThrowsAsync<NotSupportedException>(() => WriteAsync(order));
	}

	/// <summary>Checks that FIX tag 41 contains the order ID assigned by Swissquote.</summary>
	[TestMethod]
	public async Task CancelAndReplaceUseTheVenueOrderId()
	{
		var cancel = new OrderCancelMessage
		{
			TransactionId = 3, OriginalTransactionId = 2, OrderStringId = "FX42", SecurityId = EurUsd, Side = Sides.Sell,
		};
		IsTrue((await WriteAsync(cancel)).Contains("|41=FX42|11=3|"));
		cancel.OrderStringId = null;
		await ThrowsAsync<InvalidOperationException>(() => WriteAsync(cancel));

		var replace = new OrderReplaceMessage
		{
			TransactionId = 4, OriginalTransactionId = 2, OldOrderId = 1234, SecurityId = EurUsd,
			Side = Sides.Sell, OrderType = OrderTypes.Limit, Price = 1.01m, Volume = 1000,
		};
		IsTrue((await WriteAsync(replace)).Contains("|41=1234|11=4|"));
	}

	/// <summary>Checks single-level quote requests and cancellation by the original request ID.</summary>
	[TestMethod]
	public async Task LevelOneUsesTopOfBookAndUnsubscribesByRequestId()
	{
		var md = new MarketDataMessage { TransactionId = 5, SecurityId = EurUsd, DataType2 = DataType.Level1, IsSubscribe = true };
		IsTrue((await WriteAsync(md)).Contains("|262=5|263=1|264=1|265=0|267=2|269=0|269=1|146=1|55=EUR/USD|"));
		md.TransactionId = 6;
		md.OriginalTransactionId = 5;
		md.IsSubscribe = false;
		IsTrue((await WriteAsync(md)).Contains("|262=5|263=2|10="));
	}
}
