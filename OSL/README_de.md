# OSL-Konnektor
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Öffnen Sie das BTC/USD-Orderbuch von OSL Hong Kong ProTrade.**

:::cards
### Öffentliche Marktdaten

Wählen Sie **OSL**. Lassen Sie für öffentliche Kurse beide Schlüsselfelder leer. Suchen Sie `BTCUSD@OSL` und öffnen Sie das Orderbuch.

Per WebSocket erhalten Sie Kurse, Abschlüsse und Orderbuchdaten mit bis zu 15 Preisstufen je Seite. Der Konnektor nutzt REST für Instrumente, Kerzen sowie das Erteilen und Stornieren von Aufträgen. Änderungen am Guthaben, Auftragsstatus und Ausführungen werden per WebSocket übermittelt.

### API-Zugang

OSL gewährt gewöhnlichen Privatanlegern keinen Zugang zur Handels-API. Öffentliche Kurse und das Merkmal `retailAvailable` beziehen sich auf das Instrument. Klären Sie die Berechtigung Ihres Kontos vor dem Handel mit OSL.

- **PI** (`IsProfessional`) - Nur für professionelle Anleger aktivieren. Dann werden Instrumente nach `piAvailable` statt `retailAvailable` ausgewählt. Die Handelsberechtigung erteilt die Börse.

### Aufträge und Profile

Für Guthaben, Aufträge und eigene Abschlüsse benötigen Sie einen API-Schlüssel von OSL Hong Kong. Limit- und Marktaufträge erfordern `SPOT_TRADE`. Geben Sie die Menge in der Basiswährung an.

Beim Laden eines OSL Global-Profils bleibt die Profil-ID erhalten. Beide Schlüsselfelder bleiben leer. Geben Sie für den Kontozugriff die Schlüssel von OSL Hong Kong ein.

- `Key` - API-Schlüssel.
- `Secret` - Geheimer API-Schlüssel.
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [WebSocket v5](https://osl.com/reference/stream-subscrition-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
