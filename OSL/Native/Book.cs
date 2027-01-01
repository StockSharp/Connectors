namespace StockSharp.OSL.Native;

sealed record Book(string Symbol, long LastUpdateId, decimal[][] Bids, decimal[][] Asks);
