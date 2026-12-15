namespace StockSharp.Connectors.Tests;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;

[TestClass]
[CLSCompliant(false)]
public class PositionOperationTests : HistoryTestBase
{
	[TestMethod]
	[DataRow(typeof(CoinW.CoinWMessageAdapter), 2)]
	[DataRow(typeof(Weex.WeexMessageAdapter), 1)]
	[DataRow(typeof(WhiteBit.WhiteBitMessageAdapter), 1)]
	[DataRow(typeof(GmoCoin.GmoCoinMessageAdapter), 0)]
	[DataRow(typeof(Zoomex.ZoomexMessageAdapter), 0)]
	public async Task ClosingPositionsNeverInvokesOrderCancellation(Type type, int expectedRequests)
	{
		const string api = "https://example.test";
		const string stream = "wss://example.test";
		const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
		using var adapter = (MessageAdapter)Activator.CreateInstance(type, new IncrementalIdGenerator());
		var clock = adapter.ReConnectionSettings.WorkingTime;
		using var key = "test-key".Secure();
		using var secret = "test-secret".Secure();
		using var passphrase = "pass".Secure();

		var clients = new List<(FieldInfo Field, IDisposable Client)>();

		// Prepare disconnected transports. The HTTP handler is entirely in memory.
		IDisposable Install(string name, params object[] args)
		{
			var field = type.GetField(name, flags);
			var client = (IDisposable)Activator.CreateInstance(field.FieldType, args);
			clients.Add((field, client));
			field.SetValue(adapter, client);
			return client;
		}

		var calls = new List<string>();
		using var http = new HttpClient(new HistoryHttpHandler(req =>
		{
			var path = req.RequestUri.AbsolutePath;
			calls.Add(path);
			var body = path switch
			{
				"/v1/perpum/allpositions" => """{"code":0,"data":{}}""",
				"/v1/perpum/positions/all" => """{"code":0,"data":[]}""",
				"/capi/v3/account/position/allPosition" or "/api/v4/collateral-account/positions" => "[]",
				_ => throw new InvalidOperationException($"Unexpected request: {path}"),
			};
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
		}));

		try
		{
			var group = new OrderGroupCancelMessage { TransactionId = 24, Mode = OrderGroupCancelModes.ClosePositions };
			IDisposable rest;
			switch (adapter)
			{
				case CoinW.CoinWMessageAdapter coinW:
					coinW.Sections = [CoinW.CoinWSections.Futures];
					rest = Install("_restClient", api, api, key, secret);
					Install("_futuresMarketClient", stream, CoinW.CoinWSections.Futures, false, null, clock);
					group.SecurityId = new() { BoardCode = BoardCodes.CoinWFutures, SecurityCode = "BTC/USDT" };
					break;
				case Weex.WeexMessageAdapter weex:
					weex.Sections = [Weex.WeexSections.Futures];
					rest = Install("_restClient", api, api, key, secret, passphrase);
					Install("_futuresMarketClient", stream, Weex.WeexSections.Futures, false, null, clock);
					break;
				case WhiteBit.WhiteBitMessageAdapter whiteBit:
					whiteBit.Key = key;
					whiteBit.Secret = secret;
					rest = Install("_restClient", api, key, secret);
					Install("_marketWsClient", stream, false, null, clock);
					Install("_userWsClient", stream, true, new Func<CancellationToken, ValueTask<string>>(_ => new("token")), clock);
					break;
				case GmoCoin.GmoCoinMessageAdapter:
					rest = Install("_restClient", api, key, secret);
					Install("_publicSocketClient", stream, rest, null, false, clock, 0);
					Install("_privateSocketClient", stream, rest, "token", true, clock, 0);
					break;
				case Zoomex.ZoomexMessageAdapter zoomex:
					zoomex.Sections = [Zoomex.ZoomexSections.Spot];
					rest = Install("_restClient", api, key, secret);
					Install("_privateSocket", stream, null, key, secret, clock, 0);
					type.GetField("_isConnected", flags).SetValue(zoomex, true);
					break;
				default:
					throw new NotSupportedException(type.Name);
			}

			HistoryHttpHandler.ReplaceClient(rest, http, "_http");
			var operate = type.GetMethod("CancelOrderGroupAsync", flags)
				.CreateDelegate<Func<OrderGroupCancelMessage, CancellationToken, ValueTask>>(adapter);
			await operate(group, CancellationToken);
			AreEqual(expectedRequests, calls.Count);
		}
		finally
		{
			foreach (var (field, client) in clients)
			{
				field.SetValue(adapter, null);
				client.Dispose();
			}
		}
	}
}
