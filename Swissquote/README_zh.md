# Swissquote OpenWealth 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Swissquote OpenWealth 为专业客户提供交易和资产托管数据服务。**

:::cards
### API 访问

在 `Token` 中输入为 [Swissquote OpenWealth](https://www.swissquote.com/en/institutional/solutions/technology/apis/securities-cryptos) 签发的 OAuth 令牌。个人账户进行外汇或差价合约交易时，请选择 **Swissquote FX/CFD FIX**。

### 投资组合

选择证券账户，比较持股数量与未成交卖单数量。

### 交易模拟器

默认启用 `IsDemo`，交易请求会发送到模拟器。托管数据单独使用 `CustodyEndpoint`。启用 `IsDryRun` 可验证订单而不执行交易。
:::
