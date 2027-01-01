namespace StockSharp.RobinhoodCrypto.Native;

sealed record CryptoOrder(Guid Id, string AccountNumber, string Symbol, Guid ClientOrderId, string Side,
	string Type, string State, DateTime UpdatedAt, decimal? AveragePrice, decimal FilledAssetQuantity,
	decimal? FeeCharged, OrderConfig MarketOrderConfig, OrderConfig LimitOrderConfig, OrderConfig StopLossOrderConfig,
	OrderConfig StopLimitOrderConfig, Fill[] Executions);
