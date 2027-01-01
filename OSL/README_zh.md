# OSL 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**查看 OSL Hong Kong ProTrade 的 BTC/USD 订单簿。**

:::cards
### 公开行情

选择 **OSL**。查看公开行情时，将两个密钥字段留空。搜索 `BTCUSD@OSL` 并打开订单簿。

连接器通过 WebSocket 接收报价、逐笔成交和每侧最多 15 档的订单簿快照，通过 REST 获取交易品种和 K 线，以及提交和撤销订单。余额变动、订单状态和账户成交信息通过 WebSocket 推送。

### API 访问权限

OSL 不向普通零售客户提供交易 API 权限。公开行情和 `retailAvailable` 标记仅说明交易品种的情况。下单前请向 OSL 确认账户的 API 权限。

- **PI** (`IsProfessional`) - 仅专业投资者账户应开启此选项。开启后根据 `piAvailable` 而非 `retailAvailable` 筛选交易品种。此选项不会授予交易权限。

### 订单与连接配置

查询余额、订单和自己的成交需要 OSL Hong Kong 签发的 API 密钥。限价单和市价单需要 `SPOT_TRADE` 权限。数量以基础资产为单位。

加载 OSL Global 配置时，连接器会保留配置 ID，并将两个密钥字段留空。要访问账户，请填写 OSL Hong Kong 的密钥。

- `Key` - API 密钥。
- `Secret` - API 签名密钥。
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [WebSocket v5](https://osl.com/reference/stream-subscrition-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
