# Robinhood Crypto
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**使用美国 Robinhood Crypto 账户查看报价并交易获准的美元交易对。**

:::cards
### API 凭据

使用美国 Robinhood Crypto Trading API v2。在网页设置中创建加密货币 API 密钥并注册 Ed25519 公钥。`Key` 填写 API 密钥，`Secret` 填写以 Base64 编码的 32 字节私钥种子。Trading MCP 令牌用于独立的 Robinhood 代理连接。

### 报价和权限

连接需要读取交易对权限，最优买卖价需要读取报价权限。搜索 `BTC-USD@ROBINHOODCRYPTO`。报价随心跳轮询，不含费用。读取账户、持仓和订单需要单独授权。

### 实盘订单

按账号选择加密货币账户。市价单和限价单使用基础资产数量。v2 阶梯费率订单要求合格账户、允许 API 交易的美元交易对和下单权限。订单会在真实市场执行。重新连接后请先加载未完成订单再撤单。
:::

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
