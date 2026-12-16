namespace StockSharp.AlphaVantage;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;

using Ecng.Common;

using StockSharp.Localization;
using StockSharp.Messages;

partial class AlphaVantageMessageAdapter : IValidatableObject
{
	/// <summary>
	/// Initializes a new instance of the <see cref="AlphaVantageMessageAdapter"/>.
	/// </summary>
	/// <param name="transactionIdGenerator">Transaction id generator.</param>
	public AlphaVantageMessageAdapter(IdGenerator transactionIdGenerator)
		: base(transactionIdGenerator)
	{
		this.AddMarketDataSupport();

		this.AddSupportedCandleTimeFrames(AllTimeFrames);

		IterationInterval = TimeSpan.FromSeconds(1);
	}

	/// <inheritdoc />
	public override string[] AssociatedBoards { get; } = [BoardCodes.AlphaVantage];

	IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext)
		=> this.ValidateRequired(a => a.Token);

	/// <inheritdoc />
	protected override async ValueTask ConnectAsync(ConnectMessage msg, CancellationToken token)
	{
		if (!await this.ValidateConnectionAsync(token))
			return;

		_alphaClient = new(QueryEndpoint, IterationInterval) { Parent = this };

		await base.ConnectAsync(msg, token);
	}
}
