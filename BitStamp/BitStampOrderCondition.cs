namespace StockSharp.BitStamp;

using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;

/// <summary>Bank transfer types accepted by Bitstamp.</summary>
[DataContract]
public enum BitStampWireTypes
{
	/// <summary>Single Euro Payments Area transfer.</summary>
	[EnumMember]
	[Display(Name = "SEPA")]
	Sepa,

	/// <summary>International wire transfer.</summary>
	[EnumMember]
	International,
}

/// <summary>
/// <see cref="BitStamp"/> order condition.
/// </summary>
[Serializable]
[DataContract]
[Display(
	ResourceType = typeof(LocalizedStrings),
	Name = LocalizedStrings.BitStampKey)]
public class BitStampOrderCondition : BaseWithdrawOrderCondition, IStopLossOrderCondition
{
	/// <summary>
	/// Initializes a new instance of the <see cref="BitStampOrderCondition"/>.
	/// </summary>
	public BitStampOrderCondition()
	{
	}

	/// <summary>
	/// Activation price, when reached an order will be placed.
	/// </summary>
	[DataMember]
	[Display(
		ResourceType = typeof(LocalizedStrings),
		Name = LocalizedStrings.StopPriceKey,
		Description = LocalizedStrings.StopPriceDescKey,
		GroupName = LocalizedStrings.StopLossKey,
		Order = 0)]
	public decimal? StopPrice
	{
		get => (decimal?)Parameters.TryGetValue(nameof(StopPrice));
		set => Parameters[nameof(StopPrice)] = value;
	}

	/// <summary>Required transfer type for bank withdrawals.</summary>
	[DataMember]
	[Display(ResourceType = typeof(LocalizedStrings), Name = LocalizedStrings.TypeKey, GroupName = LocalizedStrings.BankWireKey)]
	public BitStampWireTypes? WireType
	{
		get => (BitStampWireTypes?)Parameters.TryGetValue(nameof(WireType));
		set => Parameters[nameof(WireType)] = value;
	}

	decimal? IStopLossOrderCondition.ClosePositionPrice
	{
		get => null;
		set { }
	}
	decimal? IStopLossOrderCondition.ActivationPrice
	{
		get => StopPrice;
		set => StopPrice = value;
	}
	bool IStopLossOrderCondition.IsTrailing
	{
		get => false;
		set { }
	}
}