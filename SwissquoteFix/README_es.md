# Swissquote FX/CFD FIX
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Opere con divisas y CFD mediante una sesión FIX 4.4 de Swissquote.**

:::cards
### Acceso para particulares

Swissquote ofrece FIX 4.4 a particulares autorizados. En Suiza exige un depósito mínimo de 50 000 USD. Solicite al banco la sesión de prueba y la lista de instrumentos. Para operar en producción debe autorizar la IP de origen.

### Configuración de la sesión

Introduzca los datos del banco en `Address` (servidor y puerto), `SenderCompId`, `TargetCompId`, `Login` y `Password`. La dirección determina el entorno. La opción de demostración por sí sola no cambia la dirección. Use un perfil por sesión y mantenga activa la validación TLS.

### Cotizaciones y órdenes de prueba

Compruebe el mejor precio de compra y venta de un instrumento habilitado como `EUR/USD@SWSQ` o `#DE40@SWSQ`. Pruebe las órdenes de mercado y limitadas en la demo. La lista local es orientativa. Para custodia de valores use Swissquote OpenWealth.
:::

[Swissquote FIX API](https://www.swissquote.com/en-ch/private/trade/platforms/forex-cfds/fix-api) · [FIX 4.4 PDF](https://library.swissquote.com/cdn/2958/ql/sqfx-fix-api-specification-v3-1.pdf)
