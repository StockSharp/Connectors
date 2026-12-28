namespace StockSharp.ETrade.Native;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

using Ecng.Common;

static class ETradeSigner
{
	private static string Encode(string value) => value.DataEscape().Replace("%7E", "~");

	public static string Sign(string method, Uri uri, string consumerKey, string consumerSecret, string token, string tokenSecret, string timestamp, string nonce, bool includeVersion = false, string verifier = null)
	{
		var parameters = Parameters(consumerKey, token, timestamp, nonce, verifier);
		if (includeVersion)
			parameters["oauth_version"] = "1.0";
		foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var pair = part.Split('=', 2);
			parameters[Uri.UnescapeDataString(pair[0])] = pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
		}

		var normalized = parameters.Select(p => $"{Encode(p.Key)}={Encode(p.Value)}").Join("&");
		var baseUri = $"{uri.Scheme}://{uri.Host}{(uri.IsDefaultPort ? string.Empty : $":{uri.Port}")}{uri.AbsolutePath}";
		var source = $"{method.ToUpperInvariant()}&{Encode(baseUri)}&{Encode(normalized)}";
		using var hmac = new HMACSHA1($"{Encode(consumerSecret)}&{Encode(tokenSecret)}".UTF8());
		return hmac.ComputeHash(source.UTF8()).Base64();
	}

	private static SortedDictionary<string, string> Parameters(string consumerKey, string token, string timestamp, string nonce, string verifier)
	{
		var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
		{
			["oauth_consumer_key"] = consumerKey, ["oauth_nonce"] = nonce,
			["oauth_signature_method"] = "HMAC-SHA1", ["oauth_timestamp"] = timestamp,
		};
		if (token is null)
			parameters["oauth_callback"] = "oob";
		else
			parameters["oauth_token"] = token;
		if (verifier is not null)
			parameters["oauth_verifier"] = verifier;
		return parameters;
	}

	public static string CreateHeader(string method, Uri uri, string consumerKey, string consumerSecret, string token, string tokenSecret, string verifier = null)
	{
		var timestamp = DateTime.UtcNow.ToUnix().ToString();
		var nonce = Guid.NewGuid().ToString("N");
		var fields = Parameters(consumerKey, token, timestamp, nonce, verifier);
		fields["oauth_signature"] = Sign(method, uri, consumerKey, consumerSecret, token, tokenSecret, timestamp, nonce, verifier: verifier);
		return "OAuth " + fields.Select(p => $"{p.Key}=\"{Encode(p.Value)}\"").Join(",");
	}
}
