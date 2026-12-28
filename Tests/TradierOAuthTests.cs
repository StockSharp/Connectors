namespace StockSharp.Connectors.Tests;

using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Tradier;

[TestClass]
public class TradierOAuthTests : BaseTestClass
{
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task AuthorizesTheSelectedMarket(bool demo)
	{
		using var adapter = new TradierMessageAdapter(new IncrementalIdGenerator()) { IsDemo = demo, Token = "manual".Secure() };
		var browser = new TestOAuthBrowser();
		await ((IOAuthAdapter)adapter).AuthorizeAsync(browser, CancellationToken);
		AreEqual(10L, browser.ServiceId);
		AreEqual(demo, browser.IsDemo);
		IsNull(adapter.Token);
	}

	[TestMethod]
	public async Task CancelPreservesManualToken()
	{
		using var adapter = new TradierMessageAdapter(new IncrementalIdGenerator()) { Token = "manual".Secure() };
		await Assert.ThrowsAsync<System.OperationCanceledException>(() => ((IOAuthAdapter)adapter).AuthorizeAsync(new TestOAuthBrowser(), new(true)));
		AreEqual("manual", adapter.Token.UnSecure());
	}
}
