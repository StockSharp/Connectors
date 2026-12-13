# CSV 连接器
[English](README.md) | [Русский](README_ru.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**用券商导出的文件做回测。** 将已有的成交、报价或 K 线文件导入 StockSharp，直接验证策略。

:::cards
### 本地文件

选择数据类型，指定时间、价格和成交量对应的列。为不同格式的文件分别保存设置。

### 核对结果

先导入一天的数据。将首笔成交时间和末笔价格与原文件核对，再载入剩余数据。

### 历史回测

在 **Designer** 用前半段历史数据设定规则，保持参数不变，在后半段测试。
:::
