namespace StockSharp.Tinkoff;

using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;

/// <summary>
/// <see cref="Tinkoff"/> order condition.
/// </summary>
[Serializable]
[DataContract]
[Display(
	ResourceType = typeof(LocalizedStrings),
	Name = LocalizedStrings.TinkoffKey)]
public class TinkoffOrderCondition : OrderCondition, IStopLossOrderCondition, ITakeProfitOrderCondition
{
	/// <summary>
	/// Initializes a new instance of the <see cref="TinkoffOrderCondition"/>.
	/// </summary>
	public TinkoffOrderCondition()
	{
	}

	/// <summary>
	/// Trigger price.
	/// </summary>
	[DataMember]
	public decimal? TriggerPrice
	{
		get => (decimal?)Parameters.TryGetValue(nameof(TriggerPrice));
		set => Parameters[nameof(TriggerPrice)] = value;
	}

	/// <summary>
	/// Close position price.
	/// </summary>
	[DataMember]
	public decimal? Price
	{
		get => (decimal?)Parameters.TryGetValue(nameof(Price));
		set => Parameters[nameof(Price)] = value;
	}

	/// <summary>
	/// Use a take-profit order instead of a stop-loss or stop-limit order.
	/// </summary>
	[DataMember]
	public bool IsTakeProfit
	{
		get => (bool?)Parameters.TryGetValue(nameof(IsTakeProfit)) ?? IsTrailing;
		set => Parameters[nameof(IsTakeProfit)] = value;
	}

	decimal? IStopLossOrderCondition.ClosePositionPrice { get => IsTakeProfit ? null : Price; set => Price = value; }
	decimal? ITakeProfitOrderCondition.ClosePositionPrice { get => IsTakeProfit ? Price : null; set => Price = value; }

	decimal? IStopLossOrderCondition.ActivationPrice
	{
		get => IsTakeProfit ? null : TriggerPrice;
		set => SetTrigger(value, false);
	}

	decimal? ITakeProfitOrderCondition.ActivationPrice
	{
		get => IsTakeProfit ? TriggerPrice : null;
		set => SetTrigger(value, true);
	}

	private void SetTrigger(decimal? value, bool takeProfit)
	{
		if (value == null && takeProfit != IsTakeProfit)
			return;

		IsTakeProfit = takeProfit;
		TriggerPrice = value;
	}

	/// <inheritdoc />
	[DataMember]
	public bool IsTrailing
	{
		get => (bool?)Parameters.TryGetValue(nameof(IsTrailing)) ?? false;
		set => Parameters[nameof(IsTrailing)] = value;
	}

	/// <summary>
	/// Instant execution flag (for trailing stop orders).
	/// </summary>
	[DataMember]
	public bool InstantExecution
	{
		get => (bool?)Parameters.TryGetValue(nameof(InstantExecution)) ?? false;
		set => Parameters[nameof(InstantExecution)] = value;
	}

	/// <summary>
	/// Distance from the best observed price.
	/// </summary>
	[DataMember]
	public decimal? TrailingIndent
	{
		get => (decimal?)Parameters.TryGetValue(nameof(TrailingIndent));
		set => Parameters[nameof(TrailingIndent)] = value;
	}

	/// <summary>
	/// Interpret the trailing distance as a percentage.
	/// </summary>
	[DataMember]
	public bool IsIndentPercent
	{
		get => (bool?)Parameters.TryGetValue(nameof(IsIndentPercent)) ?? false;
		set => Parameters[nameof(IsIndentPercent)] = value;
	}

	/// <summary>
	/// Protective spread of the trailing stop.
	/// </summary>
	[DataMember]
	public decimal? TrailingSpread
	{
		get => (decimal?)Parameters.TryGetValue(nameof(TrailingSpread));
		set => Parameters[nameof(TrailingSpread)] = value;
	}

	/// <summary>
	/// Interpret the protective spread as a percentage.
	/// </summary>
	[DataMember]
	public bool IsSpreadPercent
	{
		get => (bool?)Parameters.TryGetValue(nameof(IsSpreadPercent)) ?? false;
		set => Parameters[nameof(IsSpreadPercent)] = value;
	}
}
