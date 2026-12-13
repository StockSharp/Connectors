# Bitbank コネクター
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

**bitbankの円建て取引を約定ごとに再現。** StockSharpでローソク足と歩み値を取得し、始値から終値までの値動きを確認できます。

:::cards
### まずはチャートから

**Hydra** でBTC/JPYの1分足を1日分保存し、高値と安値の差が最も大きい1分間を探します。

### 約定ごとに確認

その1分間の歩み値を読み込み、先に高値を付けたのか、安値を付けたのかを調べます。

### 条件の順序を検証

**Designer** で約定を再生し、ロボットのどの価格条件が最初に成立したかを確認します。
:::
