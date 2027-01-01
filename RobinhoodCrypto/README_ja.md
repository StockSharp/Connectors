# Robinhood Crypto
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

**米国の Robinhood Crypto 口座で気配値を確認し、取引可能な米ドル建ての通貨ペアを売買できます。**

:::cards
### API の認証情報

米国の Robinhood Crypto Trading API v2 を使用します。ウェブで API キーを作成し、Ed25519 の公開鍵を登録してください。`Key` に API キー、`Secret` に Base64 形式の 32 バイトの秘密鍵シードを入力します。Trading MCP トークンは別の Robinhood エージェント接続用です。

### 気配値とアクセス権限

接続には銘柄の読み取り権限、最良気配の取得には価格の読み取り権限が必要です。`BTC-USD@ROBINHOODCRYPTO` を検索します。気配はハートビートごとに取得され、手数料を含みません。口座、保有資産、注文にはそれぞれ読み取り権限が必要です。

### 実口座での注文

口座番号で暗号資産口座を選択します。成行注文と指値注文は基軸資産の数量で指定します。v2 の段階制手数料対象注文には利用可能な口座、API 取引可能な米ドル建てペアと発注権限が必要です。実際に発注されます。再接続後は未約定注文を読み込んでから取り消してください。
:::

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
