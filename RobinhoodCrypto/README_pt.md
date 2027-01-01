# Robinhood Crypto
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [日本語](README_ja.md)

**Consulte cotações e negocie pares em USD disponíveis na sua conta americana da Robinhood Crypto.**

:::cards
### Credenciais da API

Use a Robinhood Crypto Trading API v2 dos EUA. Crie uma chave de API na web e registre a chave pública Ed25519. Em `Key`, informe a chave de API e, em `Secret`, a semente privada de 32 bytes em Base64. O token de Trading MCP pertence à conexão separada de agente da Robinhood.

### Cotações e permissões

Permita a leitura de produtos para conectar e de cotações para obter os melhores preços de compra e venda. Procure `BTC-USD@ROBINHOODCRYPTO`. As cotações são consultadas a cada intervalo e excluem taxas. Contas, posições e ordens precisam de permissões de leitura próprias.

### Ordens reais

Selecione a conta pelo número. Ordens a mercado e limitadas usam unidades do ativo base. As ordens v2 com tarifas por nível exigem conta habilitada, par em USD autorizado e permissão para operar. São ordens reais. Após reconectar, carregue as ordens abertas antes de cancelar.
:::

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
