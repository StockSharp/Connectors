# Swissquote OpenWealth Connector
[Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Swissquote OpenWealth connects professional clients to the bank’s trading and custody services.**

:::cards
### API access

Enter the OAuth token issued for [Swissquote OpenWealth](https://www.swissquote.com/en/institutional/solutions/technology/apis/securities-cryptos) in `Token`. For a retail FX or CFD session, select **Swissquote FX/CFD FIX**.

### Portfolio

Select the securities account and compare the number of shares held with the quantity in open sell orders.

### Trading simulator

`IsDemo` selects simulated trading by default. Custody uses `CustodyEndpoint` independently. Enable `IsDryRun` to validate an order without sending it for execution.
:::
