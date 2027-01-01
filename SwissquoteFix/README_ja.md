# Swissquote FX/CFD FIX
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

**Swissquote の FIX 4.4 セッションで FX と CFD を取引できます。**

:::cards
### 個人向けの利用条件

Swissquote は承認済みの個人投資家に FIX 4.4 を提供しています。スイスの最低預入額は 50,000 米ドルです。銀行にデモ接続と取引可能な銘柄一覧を申請してください。本番接続には送信元 IP の承認が必要です。

### セッションの設定

銀行から指定された `Address`（ホストとポート）、`SenderCompId`、`TargetCompId`、`Login`、`Password` を入力します。接続先アドレスで環境が決まります。デモ設定だけでは切り替わりません。セッションごとにプロファイルを分け、TLS 証明書の検証を有効にしてください。

### 気配値とデモ注文

`EUR/USD@SWSQ` や `#DE40@SWSQ` など口座で利用できる銘柄の最良気配を確認し、デモで成行注文と指値注文をテストします。ローカル銘柄一覧は参考情報です。証券保管には Swissquote OpenWealth を使用してください。
:::

[Swissquote FIX API](https://www.swissquote.com/en-ch/private/trade/platforms/forex-cfds/fix-api) · [FIX 4.4 PDF](https://library.swissquote.com/cdn/2958/ql/sqfx-fix-api-specification-v3-1.pdf)
