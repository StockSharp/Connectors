# Robinhood Crypto
[Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Check crypto quotes and trade eligible USD pairs in a US Robinhood Crypto account.**

:::cards
### API credentials

Use the US Robinhood Crypto Trading API v2. Create a crypto API key in web settings and register the public key for an Ed25519 key pair. Enter the API key in `Key` and the Base64-encoded 32-byte private seed in `Secret`. Trading MCP tokens belong to the separate Robinhood agent connection.

### Quotes and permissions

Allow product reads for connection and quote reads for best bid and ask. Search for `BTC-USD@ROBINHOODCRYPTO`. Quotes are polled every heartbeat and exclude fees. Account, holding and order reads need their own permissions.

### Live orders

Select the crypto account by its account number. Market and limit orders use asset units. V2 fee-tier orders require an eligible account, an API-tradable USD pair and order permission. These are live orders. Load open orders before cancelling after reconnecting.
:::

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
