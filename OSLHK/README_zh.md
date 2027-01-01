# OSL Hong Kong
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

OSL Hong Kong 在 `OSLHK` 板块提供现货行情、订单簿快照、最近成交和历史 K 线。连接器定期轮询 REST API。交易活跃时，快照可能无法包含两次查询之间的全部成交。

选择 OSL Hong Kong。查看公开行情时，将两个密钥字段留空。搜索 `BTCUSD@OSLHK` 并打开订单簿。

OSL 不向普通零售客户提供交易 API 权限。公开行情和 `retailAvailable` 标记仅说明交易品种的情况。下单前请向 OSL 确认账户的 API 权限。

查询余额、订单和自己的成交需要 OSL Hong Kong 签发的 API 密钥。限价单和市价单需要 `SPOT_TRADE` 权限。数量以基础资产为单位。OSL Global 使用独立的密钥。

- `Key` - API 密钥。
- `Secret` - API 签名密钥。
- `IsProfessional` - 仅专业投资者账户应开启此选项。开启后根据 `piAvailable` 而非 `retailAvailable` 筛选交易品种。此选项不会授予交易权限。

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
