namespace StockSharp.Connectors.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.Serialization;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.ETrade;
using StockSharp.Messages;

[TestClass]
public class ETradeTests : BaseTestClass
{
	private sealed class Browser : IOAuthBrowser
	{
		public Task<string> RequestVerifierAsync(Uri uri, CancellationToken token)
		{
			Assert.AreEqual("https://us.etrade.com/e/t/etws/authorize?key=public&token=req%2B1", uri.AbsoluteUri);
			return Task.FromResult("check");
		}

		public Task OpenAsync(Uri uri, string code, CancellationToken token) => throw new NotSupportedException();
		public Task AuthorizeAsync(long id, bool demo, CancellationToken token) => throw new NotSupportedException();
	}

	private sealed class Service(bool reject) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Assert.AreEqual(HttpMethod.Get, request.Method);
			var header = request.Headers.Authorization.ToString();
			Assert.IsTrue(header.StartsWith("OAuth "));
			Assert.IsTrue(header.Contains("oauth_signature=\""));
			Assert.IsFalse(header.Contains("app-secret") || header.Contains("temp-secret"));
			if (request.RequestUri.AbsoluteUri == "https://api.etrade.com/oauth/request_token")
			{
				Assert.IsTrue(header.Contains("oauth_callback=\"oob\""));
				Assert.IsFalse(header.Contains("oauth_token="));
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = new StringContent("oauth_token=req%2B1&oauth_token_secret=temp-secret&oauth_callback_confirmed=false"),
				});
			}

			Assert.AreEqual("https://api.etrade.com/oauth/access_token", request.RequestUri.AbsoluteUri);
			Assert.IsTrue(header.Contains("oauth_token=\"req%2B1\""));
			Assert.IsTrue(header.Contains("oauth_verifier=\"check\""));
			return Task.FromResult(new HttpResponseMessage(reject ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
			{
				Content = new StringContent("oauth_token=approved&oauth_token_secret=approved%2Bsecret"),
			});
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task ExchangesBrowserVerifierWithoutLosingExistingCredentials(bool reject)
	{
		using var adapter = new ETradeMessageAdapter(new IncrementalIdGenerator())
		{
			Key = "public".Secure(), Secret = "app-secret".Secure(), Token = "old".Secure(), AccessSecret = "old-secret".Secure(),
		};
		using var http = new HttpClient(new Service(reject));
		if (reject)
			await Assert.ThrowsAsync<HttpRequestException>(() => adapter.AuthorizeAsync(new Browser(), http, CancellationToken));
		else
			await adapter.AuthorizeAsync(new Browser(), http, CancellationToken);
		AreEqual(reject ? "old" : "approved", adapter.Token.UnSecure());
		AreEqual(reject ? "old-secret" : "approved+secret", adapter.AccessSecret.UnSecure());
	}

	[TestMethod]
	public async Task SettingsRoundTripKeepsConnectionOptions()
	{
		var source = new ETradeMessageAdapter(new IncrementalIdGenerator())
		{
			Key = "public".Secure(),
			Secret = "secret".Secure(),
			Token = "token".Secure(),
			AccessSecret = "access".Secure(),
			IsDemo = true,
			RestEndpoint = "https://rest.example.test/",
			SandboxRestEndpoint = "https://sandbox.example.test/",
		};
		var storage = new SettingsStorage();
		await source.SaveAsync(storage, CancellationToken);

		var target = new ETradeMessageAdapter(new IncrementalIdGenerator());
		await target.LoadAsync(storage, CancellationToken);

		AreEqual(source.Id, target.Id);
		AreEqual("public", target.Key.UnSecure());
		AreEqual("secret", target.Secret.UnSecure());
		AreEqual("token", target.Token.UnSecure());
		AreEqual("access", target.AccessSecret.UnSecure());
		IsTrue(target.IsDemo);
		AreEqual("https://rest.example.test/", target.RestEndpoint);
		AreEqual("https://sandbox.example.test/", target.SandboxRestEndpoint);
	}

	[TestMethod]
	public async Task ACopyArrivesWithTheSettingsItWasCopiedFrom()
	{
		var source = new ETradeMessageAdapter(new IncrementalIdGenerator())
		{
			Key = "public".Secure(),
			IsDemo = true,
		};

		var copy = (ETradeMessageAdapter)await source.CloneAsync(CancellationToken);

		AreEqual("public", copy.Key.UnSecure());
		IsTrue(copy.IsDemo);
	}
}
