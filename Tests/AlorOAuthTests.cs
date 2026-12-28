namespace StockSharp.Connectors.Tests;

using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Alor;

[TestClass]
public class AlorOAuthTests : BaseTestClass
{
	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task AuthorizesTheSelectedMarket(bool demo)
	{
		using var adapter = new AlorMessageAdapter(new IncrementalIdGenerator()) { IsDemo = demo, Token = "manual".Secure() };
		var browser = new TestOAuthBrowser();
		await ((IOAuthAdapter)adapter).AuthorizeAsync(browser, CancellationToken);
		AreEqual(16L, browser.ServiceId);
		AreEqual(demo, browser.IsDemo);
		IsNull(adapter.Token);
	}

	[TestMethod]
	public async Task CancelPreservesManualToken()
	{
		using var adapter = new AlorMessageAdapter(new IncrementalIdGenerator()) { Token = "manual".Secure() };
		await Assert.ThrowsAsync<System.OperationCanceledException>(() => ((IOAuthAdapter)adapter).AuthorizeAsync(new TestOAuthBrowser(), new(true)));
		AreEqual("manual", adapter.Token.UnSecure());
	}
}
