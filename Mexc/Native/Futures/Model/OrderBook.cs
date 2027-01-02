namespace StockSharp.Mexc.Native.Futures.Model;

sealed record OrderBook(string Symbol, long FirstUpdateId, long FinalUpdateId, DateTime EventTime, QuoteChange[] Bids, QuoteChange[] Asks);
