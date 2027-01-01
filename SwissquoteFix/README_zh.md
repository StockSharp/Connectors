# Swissquote FX/CFD FIX
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**通过 Swissquote FIX 4.4 会话交易外汇和差价合约。**

:::cards
### 个人交易者的接入条件

Swissquote 向获批的个人交易者提供 FIX 4.4。瑞士网站列出的最低存款额为 50,000 美元。请向银行申请测试会话和可用产品清单。正式环境需要批准来源 IP。

### 会话设置

输入银行提供的 `Address`（主机和端口）、`SenderCompId`、`TargetCompId`、`Login` 和 `Password`。服务器地址决定环境，模拟选项不会切换地址。为每个会话建立独立配置并启用 TLS 证书验证。

### 报价和模拟订单

使用账户获准交易的产品，如 `EUR/USD@SWSQ` 或 `#DE40@SWSQ`。检查最优买卖价后，在模拟环境测试市价单和限价单。本地清单仅供参考。证券托管请使用 Swissquote OpenWealth。
:::

[Swissquote FIX API](https://www.swissquote.com/en-ch/private/trade/platforms/forex-cfds/fix-api) · [FIX 4.4 PDF](https://library.swissquote.com/cdn/2958/ql/sqfx-fix-api-specification-v3-1.pdf)
