namespace StockSharp.Connectors.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.cTrader;

[TestClass]
public class cTraderOAuthTests : BaseTestClass
{
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task AuthorizesTheSelectedMarket(bool demo)
	{
		using var adapter = new cTraderMessageAdapter(new IncrementalIdGenerator()) { IsDemo = demo };
		var browser = new TestOAuthBrowser();
		await ((IOAuthAdapter)adapter).AuthorizeAsync(browser, CancellationToken);
		AreEqual(14L, browser.ServiceId);
		AreEqual(demo, browser.IsDemo);
	}
}

internal sealed class TestOAuthBrowser : IOAuthBrowser
{
	public long ServiceId { get; private set; }
	public bool IsDemo { get; private set; }

	public Task AuthorizeAsync(long serviceId, bool isDemo, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ServiceId = serviceId;
		IsDemo = isDemo;
		return Task.CompletedTask;
	}

	public Task OpenAsync(Uri uri, string code, CancellationToken token) => throw new NotSupportedException();
	public Task<string> RequestVerifierAsync(Uri uri, CancellationToken token) => throw new NotSupportedException();
}
