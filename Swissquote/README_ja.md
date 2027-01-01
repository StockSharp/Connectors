# Swissquote OpenWealth コネクター
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

**Swissquote OpenWealth では、プロ顧客が取引と預かり資産の情報を管理できます。**

:::cards
### API の利用

[Swissquote OpenWealth](https://www.swissquote.com/en/institutional/solutions/technology/apis/securities-cryptos) 用に発行された OAuth トークンを `Token` に入力します。個人口座で FX や CFD を取引する場合は **Swissquote FX/CFD FIX** を選択してください。

### ポートフォリオ

口座を選び、保有株数と有効な売り注文の数量を比較します。

### 取引シミュレーター

初期設定では `IsDemo` が有効で、取引にはシミュレーターを使用します。資産情報の取得先は別途 `CustodyEndpoint` で指定します。`IsDryRun` を有効にすると約定させずに注文を検証できます。
:::
