namespace StockSharp.Connectors.Tests;

using System;
using System.Threading.Tasks;

using Ecng.Common;
using Ecng.UnitTesting;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using StockSharp.Messages;
using StockSharp.Rss;

/// <summary>RSS descriptions can be exposed as summary or content depending on the item link.</summary>
[TestClass]
public class RssStoryTests : BaseTestClass
{
	[TestMethod]
	[DataRow("")]
	[DataRow("<link>https://example.test/article</link>")]
	[Timeout(10000, CooperativeCancellation = true)]
	public async Task FeedItemKeepsDescriptionWithOrWithoutLink(string link)
	{
		var now = DateTime.UtcNow;
		await using var server = new HistoryHttpServer(() =>
			$"""
			<rss version="2.0"><channel>
				<title>Feed</title><link>https://example.test/</link><description>News</description>
				<item><title>Headline</title><guid isPermaLink="false">one</guid>{link}
				<pubDate>{now:R}</pubDate><description>Article body</description></item>
			</channel></rss>
			""", CancellationToken);
		using var adapter = new RssMessageAdapter(new IncrementalIdGenerator()) { Address = server.Address.ToString() };
		var received = new TaskCompletionSource<NewsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		adapter.NewOutMessageAsync += (message, _) =>
		{
			if (message is NewsMessage news)
				received.TrySetResult(news);

			return default;
		};

		await adapter.SendInMessageAsync(new ConnectMessage(), CancellationToken);
		await adapter.SendInMessageAsync(new MarketDataMessage
		{
			TransactionId = 1,
			IsSubscribe = true,
			DataType2 = DataType.News,
			From = now.AddMinutes(-1),
			To = now.AddMinutes(1),
		}, CancellationToken);

		var item = await received.Task.WaitAsync(CancellationToken);
		AreEqual("Article body", item.Story);
	}
}
