# BTSE 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**在 BTSE 现货和合约市场间切换。** 通过 StockSharp 核对合约面值、跟踪成交并分批平仓。

:::cards
### 期货

期货委托输入整数张合约。先换算成对应的标的数量，再与现货订单比较。

### 订单管理

部分平仓时开启 **Reduce Only**，让订单只能减仓，避免反向开仓。

### 测试网

在 [BTSE 测试平台](https://stocksharp.com/s/o0vEuE7w/) 尝试提交期货订单，部分平仓后核对剩余仓位。
:::
