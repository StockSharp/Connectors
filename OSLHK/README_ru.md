# OSL Hong Kong
[English](README.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

Коннектор OSL Hong Kong получает спотовые котировки, снимки стакана, последние сделки и историю свечей на доске `OSLHK`. Он опрашивает REST API по таймеру. При высокой активности между запросами часть сделок может не попасть в снимок.

Выберите OSL Hong Kong. Для публичных данных оставьте оба поля ключей пустыми. Найдите `BTCUSD@OSLHK` и откройте стакан.

Обычным розничным клиентам OSL не предоставляет доступ к торговому API. Открытые котировки и признак `retailAvailable` относятся к инструменту. До отправки заявок уточните доступ для своего счёта у OSL.

Для баланса, заявок и собственных сделок нужен ключ API от OSL Hong Kong. Для лимитных и рыночных заявок требуется право `SPOT_TRADE`. Объём задаётся в базовом активе. У OSL Global отдельные ключи.

- `Key` - ключ API.
- `Secret` - секретный ключ API.
- `IsProfessional` - Включайте только для счёта профессионального инвестора. Список инструментов формируется по признаку `piAvailable` вместо `retailAvailable`. Право торговли выдаёт площадка.

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
