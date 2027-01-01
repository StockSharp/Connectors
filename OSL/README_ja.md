# OSL コネクタ
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

**OSL Hong Kong ProTrade で BTC/USD の板を開きます。**

:::cards
### 公開市場データ

**OSL** を選択します。公開データのみの場合はキーの両欄を空にします。`BTCUSD@OSL` を検索して板を開きます。

気配値、約定履歴、売買それぞれ最大 15 本の板のスナップショットは WebSocket で受信します。銘柄とローソク足の取得、発注、注文の取消には REST を使用します。残高の変動、注文状況、口座の約定情報は WebSocket で配信されます。

### API の利用権限

一般の個人投資家には OSL の取引 API の利用権限が付与されません。公開相場と `retailAvailable` は銘柄に関する情報です。注文前に口座の API 利用権限を OSL にご確認ください。

- **PI** (`IsProfessional`) - プロ投資家の口座に限り有効にします。銘柄の判定に `retailAvailable` の代わりに `piAvailable` を使います。取引権限は付与されません。

### 注文とプロファイル

残高、注文、自分の約定の照会には OSL Hong Kong 発行の API キーが必要です。指値注文と成行注文には `SPOT_TRADE` 権限が必要です。数量は基軸資産の単位で指定します。

OSL Global のプロファイルを読み込むと、ID は保持され、キーの両欄は空になります。口座の操作には OSL Hong Kong のキーを入力してください。

- `Key` - API キー。
- `Secret` - API シークレット。
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [WebSocket v5](https://osl.com/reference/stream-subscrition-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
