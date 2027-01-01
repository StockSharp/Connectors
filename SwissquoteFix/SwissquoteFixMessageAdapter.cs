namespace StockSharp.SwissquoteFix;

using System;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.ComponentModel;
using Ecng.Serialization;

using StockSharp.Fix;
using StockSharp.Fix.Dialects;
using StockSharp.Localization;
using StockSharp.Messages;

/// <summary>Swissquote FX and CFD trading over a bank-provisioned FIX 4.4 session.</summary>
[MediaIcon(Media.MediaNames.swissquote)]
[Doc("topics/api/connectors/common/fix_protocol.html")]
[Display(
	ResourceType = typeof(SwissquoteFixDisplay),
	Name = nameof(SwissquoteFixDisplay.Name),
	Description = nameof(SwissquoteFixDisplay.Description),
	GroupName = nameof(SwissquoteFixDisplay.GroupName))]
[MessageAdapterCategory(MessageAdapterCategories.FX | MessageAdapterCategories.RealTime |
	MessageAdapterCategories.Level1 | MessageAdapterCategories.Transactions)]
public sealed class SwissquoteFixMessageAdapter : FixMessageAdapter
{
	/// <summary>Creates a single-account FIX session with certificate validation enabled.</summary>
	/// <param name="transactionIdGenerator">Transaction identifier generator.</param>
	public SwissquoteFixMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		Dialect = typeof(SwissQuoteFixDialect);
		Address = new IPEndPoint(IPAddress.None, 0);
		SslProtocol = SslProtocols.Tls12 | SslProtocols.Tls13;
		ValidateRemoteCertificates = true;
		CheckCertificateRevocation = true;
		HeartbeatInterval = TimeSpan.FromSeconds(30);
		ReConnectionSettings.Interval = TimeSpan.FromSeconds(20);
		DoNotSendAccount = true;
		SupportUnknownExecutions = true;
	}

	/// <inheritdoc />
	public override string[] AssociatedBoards => [BoardCodes.SwSq];

	/// <inheritdoc />
	public override ValueTask SendInMessageAsync(Message message, CancellationToken cancellationToken)
	{
		if (message.Type is MessageTypes.Connect or MessageTypes.ChangePassword or FixMessageTypes.ConnectAttempt)
		{
			if (Address is not (DnsEndPoint { Port: > 0 } or IPEndPoint { Port: > 0 }))
				throw new InvalidOperationException("Set the FIX host and port assigned by Swissquote.");

			if (Dialect != typeof(SwissQuoteFixDialect) || HeartbeatInterval != TimeSpan.FromSeconds(30))
				throw new InvalidOperationException("Swissquote FIX requires the Swissquote dialect and a 30-second heartbeat.");

			if (SslProtocol == SslProtocols.None || (SslProtocol & ~(SslProtocols.Tls12 | SslProtocols.Tls13)) != 0 ||
				!ValidateRemoteCertificates || !CheckCertificateRevocation)
				throw new InvalidOperationException("Swissquote FIX requires TLS and certificate validation.");

			_ = SenderCompId.ThrowIfEmpty(nameof(SenderCompId));
			_ = TargetCompId.ThrowIfEmpty(nameof(TargetCompId));
			_ = Login.ThrowIfEmpty(nameof(Login));
			_ = Password.ThrowIfEmpty(nameof(Password));
		}

		return base.SendInMessageAsync(message, cancellationToken);
	}

	/// <inheritdoc />
	public override async ValueTask<IMessageAdapter> CloneAsync(CancellationToken cancellationToken)
	{
		var storage = new SettingsStorage();
		await SaveAsync(storage, cancellationToken);
		var clone = new SwissquoteFixMessageAdapter(TransactionIdGenerator);
		await clone.LoadAsync(storage, cancellationToken);
		return clone;
	}
}
