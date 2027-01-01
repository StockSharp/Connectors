# Swissquote FX/CFD FIX
[English](README.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

Swissquote предоставляет FIX 4.4 частным трейдерам по заявке. Для Швейцарии указан минимальный депозит 50 000 долларов США. Банк выдаёт параметры тестового подключения и список инструментов. Для торговли на реальном счёте банку нужен исходящий IP-адрес.

Укажите выданные банком `Address` (сервер и порт), `SenderCompId`, `TargetCompId`, `Login` и `Password`. Среду определяет адрес сервера. Флажок деморежима сам по себе адрес не меняет. Создайте отдельный профиль для каждой сессии. Оставьте проверку сертификатов TLS включённой.

Выберите доступный на счёте инструмент, например `EUR/USD@SWSQ` или `#DE40@SWSQ`. Проверьте лучшие цены покупки и продажи, затем рыночные и лимитные заявки в деморежиме. Встроенный список примерный. Для учёта ценных бумаг используйте Swissquote OpenWealth.

[Swissquote FIX API](https://www.swissquote.com/en-ch/private/trade/platforms/forex-cfds/fix-api) · [FIX 4.4 PDF](https://library.swissquote.com/cdn/2958/ql/sqfx-fix-api-specification-v3-1.pdf)
