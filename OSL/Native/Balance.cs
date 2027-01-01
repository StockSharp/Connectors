namespace StockSharp.OSL.Native;

sealed record Balance(string Asset, decimal Total, decimal Available, long UpdateTime);
