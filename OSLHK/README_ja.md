# OSL Hong Kong
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md)

OSL Hong Kong は `OSLHK` で現物の気配値、板のスナップショット、直近の約定、過去のローソク足を提供します。コネクタは REST API を定期的に照会します。取引が集中すると、照会の間に発生した一部の約定が含まれない場合があります。

OSL Hong Kong を選択します。公開データのみの場合はキーの両欄を空にします。`BTCUSD@OSLHK` を検索して板を開きます。

一般の個人投資家には OSL の取引 API の利用権限が付与されません。公開相場と `retailAvailable` は銘柄に関する情報です。注文前に口座の API 利用権限を OSL にご確認ください。

残高、注文、自分の約定の照会には OSL Hong Kong 発行の API キーが必要です。指値注文と成行注文には `SPOT_TRADE` 権限が必要です。数量は基軸資産の単位で指定します。OSL Global のキーは別です。

- `Key` - API キー。
- `Secret` - API シークレット。
- `IsProfessional` - プロ投資家の口座に限り有効にします。銘柄の判定に `retailAvailable` の代わりに `piAvailable` を使います。取引権限は付与されません。

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
