# Robinhood Crypto
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Português](README_pt.md) | [日本語](README_ja.md)

Nutzen Sie die US-amerikanische Robinhood Crypto Trading API v2. Erstellen Sie im Web einen API-Schlüssel und registrieren Sie Ihren öffentlichen Ed25519-Schlüssel. Tragen Sie den API-Schlüssel unter `Key` und den privaten 32-Byte-Seed in Base64 unter `Secret` ein. Trading-MCP-Token gehören zur separaten Robinhood-Agentenverbindung.

Erlauben Sie das Lesen von Produkten für die Verbindung und von Kursen für Geld- und Briefpreise. Suchen Sie nach `BTC-USD@ROBINHOODCRYPTO`. Die Abfrage erfolgt bei jedem Heartbeat. Die Kurse enthalten keine Gebühren. Konten, Bestände und Aufträge benötigen eigene Leserechte.

Wählen Sie das Kryptokonto über die Kontonummer. Markt- und Limitaufträge verwenden Einheiten des Basiswerts. V2-Aufträge mit gestaffelten Gebühren setzen ein zugelassenes Konto, ein freigegebenes USD-Paar und Handelsrechte voraus. Die Aufträge sind live. Laden Sie nach jeder neuen Verbindung offene Aufträge vor der Stornierung.

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
