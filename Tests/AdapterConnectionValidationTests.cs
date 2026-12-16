namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Binance;
using StockSharp.Bitso;
using StockSharp.Dhan;
using StockSharp.ETrade;
using StockSharp.Finage;
using StockSharp.Fyers;
using StockSharp.Localization;
using StockSharp.MStock;
using StockSharp.Messages;
using StockSharp.Samco;
using StockSharp.Zebu;

[TestClass]
public class AdapterConnectionValidationTests : BaseTestClass
{
	private static void AssertRequired(IMessageAdapter adapter, params string[] expected)
	{
		var errors = new List<ValidationResult>();
		var valid = Validator.TryValidateObject(adapter, new(adapter), errors, true);
		var fields = errors.SelectMany(e => e.MemberNames).Order().ToArray();

		AreEqual(expected.Length == 0, valid, adapter.GetType().Name);
		AreEqual(expected.Order().JoinCommaSpace(), fields.JoinCommaSpace(), adapter.GetType().Name);
	}

	[TestMethod]
	public void FyersValidationUsesTheSelectedChannels()
	{
		using var adapter = new FyersMessageAdapter(new IncrementalIdGenerator())
		{
			ClientId = "  ",
			Token = new SecureString(),
		};

		AssertRequired(adapter, nameof(adapter.ClientId), nameof(adapter.Token));

		adapter.ClientId = "test-client";
		adapter.Token = "test-token".Secure();
		adapter.OrderWebSocketEndpoint = null;
		AssertRequired(adapter, nameof(adapter.OrderWebSocketEndpoint));

		adapter.RemoveTransactionalSupport();
		AssertRequired(adapter);
		adapter.MarketWebSocketEndpoint = " ";
		AssertRequired(adapter, nameof(adapter.MarketWebSocketEndpoint));
	}

	[TestMethod]
	public async Task MissingCredentialsProduceOneLocalizedResponseBeforeClientCreation()
	{
		using var fyers = new FyersMessageAdapter(new IncrementalIdGenerator());
		using var dhan = new DhanMessageAdapter(new IncrementalIdGenerator());

		foreach (var adapter in new IMessageAdapter[] { fyers, dhan })
		{
			var replies = new List<ConnectMessage>();
			adapter.NewOutMessageAsync += (message, _) =>
			{
				if (message is ConnectMessage reply)
					replies.Add(reply);

				return default;
			};

			// A second attempt must not see a partially initialized REST client.
			for (var attempt = 1; attempt <= 2; attempt++)
			{
				await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
				AreEqual(attempt, replies.Count);
				var error = replies[^1].Error;
				IsTrue(error is ValidationException, error?.ToString());
				IsTrue(error.StackTrace is null);
				IsTrue(error.Message.Contains(LocalizedStrings.ParameterIsEmptyParams.Put(LocalizedStrings.ClientCode)), error.Message);
				IsTrue(error.Message.Contains(LocalizedStrings.Token), error.Message);
			}
		}
	}

	[TestMethod]
	public async Task ConnectionTestReportsTheSettingWithoutItsValue()
	{
		using var adapter = new FyersMessageAdapter(new IncrementalIdGenerator()) { Token = "test-secret".Secure() };

		try
		{
			await adapter.ConnectAsync(CancellationToken);
			Fail("Connection succeeded without a client code.");
		}
		catch (ValidationException error)
		{
			AreEqual(LocalizedStrings.ParameterIsEmptyParams.Put(LocalizedStrings.ClientCode), error.Message);
			AreEqual(nameof(adapter.ClientId), error.ValidationResult.MemberNames.Single());
			IsTrue(error.Value is null);
		}
	}

	[TestMethod]
	public void ETradeUsesLocalizedLabelsAndTheSelectedEndpoint()
	{
		using var adapter = new ETradeMessageAdapter(new IncrementalIdGenerator());
		var errors = new List<ValidationResult>();
		IsFalse(Validator.TryValidateObject(adapter, new(adapter), errors, true));
		AreEqual(4, errors.Count);

		foreach (var label in new[] { LocalizedStrings.ApiKey, LocalizedStrings.ApiSecret, LocalizedStrings.AccessToken, LocalizedStrings.SecretKeyLabel })
			IsTrue(errors.Any(error => error.ErrorMessage == LocalizedStrings.ParameterIsEmptyParams.Put(label)), label);

		adapter.Key = "test-key".Secure();
		adapter.Secret = "test-secret".Secure();
		adapter.Token = "test-token".Secure();
		adapter.AccessSecret = "test-access-secret".Secure();
		adapter.SandboxRestEndpoint = null;
		adapter.IsDemo = false;
		AssertRequired(adapter);
		adapter.IsDemo = true;
		AssertRequired(adapter, nameof(adapter.SandboxRestEndpoint));
	}

	[TestMethod]
	public void AnonymousMarketDataDoesNotRequireTradingCredentials()
	{
		using var adapter = new BinanceMessageAdapter(new IncrementalIdGenerator());

		AssertRequired(adapter, nameof(adapter.Key), nameof(adapter.Secret));
		adapter.RemoveTransactionalSupport();
		AssertRequired(adapter);
	}

	[TestMethod]
	public void EitherRestOrStreamingCredentialsAreEnough()
	{
		using var adapter = new FinageMessageAdapter(new IncrementalIdGenerator());
		var errors = new List<ValidationResult>();
		IsFalse(Validator.TryValidateObject(adapter, new(adapter), errors, true));
		var error = errors.Single();
		AreEqual(2, error.MemberNames.Count());
		IsTrue(error.ErrorMessage.Contains(LocalizedStrings.ApiKey));
		IsTrue(error.ErrorMessage.Contains(LocalizedStrings.Token));

		adapter.ApiKey = "test-key".Secure();
		AssertRequired(adapter);
		adapter.ApiKey = null;
		adapter.StreamingToken = "test-token".Secure();
		AssertRequired(adapter);
	}

	[TestMethod]
	public void OptionalCredentialPairMustBeComplete()
	{
		using var adapter = new BitsoMessageAdapter(new IncrementalIdGenerator());

		AssertRequired(adapter);
		adapter.Key = "test-key".Secure();
		AssertRequired(adapter, nameof(adapter.Secret));
		adapter.Secret = "test-secret".Secure();
		AssertRequired(adapter);
		adapter.Key = null;
		AssertRequired(adapter, nameof(adapter.Key));
	}

	[TestMethod]
	public void RefreshAndAccessTokenUseDifferentRequiredFields()
	{
		using var adapter = new MStockMessageAdapter(new IncrementalIdGenerator());

		AssertRequired(adapter, nameof(adapter.Key), nameof(adapter.ClientCode), nameof(adapter.Password));
		adapter.Key = "test-key".Secure();
		adapter.RefreshToken = "test-refresh".Secure();
		AssertRequired(adapter, nameof(adapter.Otp));
		adapter.AccessToken = "test-session".Secure();
		AssertRequired(adapter);
	}

	[TestMethod]
	public void OAuthCanPopulateUserIdDuringSignIn()
	{
		using var adapter = new ZebuMessageAdapter(new IncrementalIdGenerator());
		AssertRequired(adapter, nameof(adapter.Key), nameof(adapter.Secret), nameof(adapter.AuthorizationCode));
		adapter.RefreshToken = "test-refresh".Secure();
		AssertRequired(adapter);
		adapter.Token = "test-session".Secure();
		AssertRequired(adapter, nameof(adapter.UserId));
		adapter.UserId = "test-user";
		AssertRequired(adapter);
		adapter.TokenExpiresAt = DateTime.UtcNow.AddMinutes(-1);
		AssertRequired(adapter);
	}

	[TestMethod]
	public void ExistingSessionDoesNotRequireFreshCredentials()
	{
		using var adapter = new SamcoMessageAdapter(new IncrementalIdGenerator());

		AssertRequired(adapter, nameof(adapter.Key), nameof(adapter.Secret));
		adapter.SessionToken = "test-session".Secure();
		AssertRequired(adapter);
	}
}
