# OSL Hong Kong
[Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

OSL Hong Kong supplies spot quotes, order book snapshots, recent trades and historical candles on the `OSLHK` board. The connector polls REST on each heartbeat. A busy market can produce more trades than a snapshot contains.

Select OSL Hong Kong and leave both credentials blank for public data. Look up `BTCUSD@OSLHK` and subscribe to its order book.

OSL does not grant API access to general retail clients. Public market data and the `retailAvailable` flag do not establish trading eligibility. Confirm your API access with OSL before submitting orders.

For balances, orders and fills, use an API key issued by OSL Hong Kong. Limit and market orders require `SPOT_TRADE`. Enter quantity in base units. OSL Global credentials are separate.

- `Key` - API key.
- `Secret` - API secret.
- `IsProfessional` - Only enable this for a professional investor account. It selects instruments marked `piAvailable` instead of `retailAvailable`. This setting grants no trading rights.

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
