# Robinhood Crypto
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Consulte cotizaciones y opere con pares en USD habilitados en una cuenta de Robinhood Crypto de EE. UU.**

:::cards
### Credenciales de la API

Utilice Robinhood Crypto Trading API v2 de EE. UU. Cree una clave de API en la web y registre su clave pública Ed25519. Introduzca la clave de API en `Key` y la semilla privada de 32 bytes en Base64 en `Secret`. El token de Trading MCP pertenece a la conexión de agente de Robinhood.

### Cotizaciones y permisos

Autorice la lectura de productos para conectarse y de cotizaciones para recibir los mejores precios. Busque `BTC-USD@ROBINHOODCRYPTO`. Los precios se consultan en cada intervalo y excluyen comisiones. Las cuentas, posiciones y órdenes requieren permisos de lectura propios.

### Órdenes reales

Seleccione la cuenta por número. Las órdenes de mercado y limitadas usan unidades del activo base. Las órdenes v2 con tarifas por nivel requieren una cuenta habilitada, un par en USD admitido y permiso para operar. Son órdenes reales. Tras reconectar, cargue las órdenes abiertas antes de cancelarlas.
:::

[Robinhood Crypto Trading API](https://robinhood.com/us/en/support/articles/crypto-api/) · [OpenAPI v2](https://docs.robinhood.com/crypto/trading/)
