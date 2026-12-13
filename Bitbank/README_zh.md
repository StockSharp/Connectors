# Bitbank 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**逐笔回放 bitbank 的日元市场。** 在 StockSharp 下载 K 线和逐笔成交，看看开盘价和收盘价之间发生了什么。

:::cards
### 先看图表

在 **Hydra** 保存 BTC/JPY 一天的分钟 K 线，找出最高价与最低价相差最大的一分钟。

### 再看逐笔成交

加载这一分钟的成交明细，根据时间判断价格先到达高点还是低点。

### 验证触发顺序

在 **Designer** 回放成交，查看机器人设置的哪个价格条件会先触发。
:::
