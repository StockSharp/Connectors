# Polygon.io 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**股票在除息日前后如何波动？** 在 StockSharp 对照 Polygon.io（现为 Massive）的股息事件与历史行情。

:::cards
### 市场事件

比较除息日前收盘价与除息日开盘价，将跳空幅度与每股股息对照。

### 历史行情

用 **Hydra** 加载多年的日 K 线，再查看跳空明显的日期开盘时的逐笔成交。

### 历史回测

在 **Designer** 用前半段历史数据设定规则，保持参数不变，在后半段测试。
:::
