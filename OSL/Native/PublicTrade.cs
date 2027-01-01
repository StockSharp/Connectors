namespace StockSharp.OSL.Native;

sealed record PublicTrade(long TrdMatchId, string Symbol, string Side, decimal Price, decimal Size, DateTime TransactTime);
