# Коннектор OSL
[English](README.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Откройте стакан BTC/USD на OSL Hong Kong ProTrade.**

:::cards
### Публичные данные

Выберите **OSL**. Для публичных данных оставьте оба поля ключей пустыми. Найдите `BTCUSD@OSL` и откройте стакан.

По WebSocket приходят котировки, сделки и снимки стакана до 15 уровней с каждой стороны. Коннектор получает список инструментов и свечи по REST. Через REST он также выставляет и отменяет заявки. По WebSocket приходят изменения баланса, статусы заявок и собственные сделки.

### Доступ к API

Обычным розничным клиентам OSL не предоставляет доступ к торговому API. Открытые котировки и признак `retailAvailable` относятся к инструменту. До отправки заявок уточните доступ для своего счёта у OSL.

Включайте **PI** (`IsProfessional`) только для счёта профессионального инвестора. Тогда коннектор выбирает инструменты с признаком `piAvailable`. Сама настройка не даёт права на торговлю.

### Заявки и профили

Для баланса, заявок и собственных сделок нужен ключ API от OSL Hong Kong. Для лимитных и рыночных заявок требуется право `SPOT_TRADE`. Объём задаётся в базовом активе.

При загрузке профиля OSL Global сохраняется его идентификатор, а поля ключей остаются пустыми. Для операций по счёту введите ключи OSL Hong Kong.

- `Key` - ключ API.
- `Secret` - секретный ключ API.
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [WebSocket v5](https://osl.com/reference/stream-subscrition-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
