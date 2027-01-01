# Conector OSL
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Abra el libro de órdenes de BTC/USD en OSL Hong Kong ProTrade.**

:::cards
### Datos públicos

Seleccione **OSL**. Deje ambos campos de claves vacíos para obtener datos públicos. Busque `BTCUSD@OSL` y abra el libro de órdenes.

OSL Hong Kong proporciona cotizaciones al contado, instantáneas del libro, operaciones recientes y velas históricas en `OSL`. El conector consulta la API REST periódicamente. Si hay mucha actividad, algunas operaciones pueden quedar fuera de las instantáneas.

### Acceso a la API

OSL no ofrece acceso a la API de negociación a los clientes minoristas ordinarios. Los datos públicos y el indicador `retailAvailable` se refieren al instrumento. Confirme los permisos de su cuenta con OSL antes de enviar órdenes.

- **PI** (`IsProfessional`) - Active esta opción solo para una cuenta de inversor profesional. Selecciona los instrumentos según `piAvailable` en lugar de `retailAvailable`. La opción no concede permisos de negociación.

### Órdenes y perfiles

Para consultar saldos, órdenes y ejecuciones propias, use una clave API de OSL Hong Kong. Las órdenes limitadas y de mercado requieren `SPOT_TRADE`. Indique el volumen en unidades del activo base.

Al cargar un perfil de OSL Global, el conector conserva su identificador y deja vacíos los dos campos de claves. Para acceder a la cuenta, introduzca las claves de OSL Hong Kong.

- `Key` - clave de API.
- `Secret` - secreto de la API.
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
