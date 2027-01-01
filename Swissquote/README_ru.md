# Коннектор Swissquote OpenWealth
[English](README.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**В Swissquote OpenWealth управляющие могут просматривать портфели клиентов и подавать заявки.**

:::cards
### Доступ к API

В поле `Token` укажите токен OAuth для [Swissquote OpenWealth](https://www.swissquote.com/en/institutional/solutions/technology/apis/securities-cryptos). Для частного счёта FX или CFD выберите **Swissquote FX/CFD FIX**.

### Портфель

Выберите счёт и сравните количество акций в портфеле с объёмом активных заявок на продажу.

### Проверка заявок

По умолчанию `IsDemo` направляет торговые запросы в симулятор. Для данных о портфеле используется отдельный адрес `CustodyEndpoint`. Включите `IsDryRun`, чтобы проверить заявку без исполнения.
:::
