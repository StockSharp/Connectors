# Conector OSL
[English](README.md) | [Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [日本語](README_ja.md)

**Abra o livro de ofertas de BTC/USD no OSL Hong Kong ProTrade.**

:::cards
### Dados públicos

Selecione **OSL**. Para dados públicos, deixe os dois campos de chaves vazios. Procure `BTCUSD@OSL` e abra o livro de ofertas.

As cotações, os negócios e os instantâneos do livro de ofertas com até 15 níveis de cada lado chegam por WebSocket. O conector usa REST para consultar instrumentos e velas, enviar ordens e cancelá-las. As alterações de saldo, as atualizações de ordens e as execuções da conta chegam por WebSocket.

### Acesso à API

A OSL não concede acesso à API de negociação a clientes de varejo comuns. Os dados públicos e o indicador `retailAvailable` referem-se ao instrumento. Confirme a permissão da sua conta com a OSL antes de enviar ordens.

- **PI** (`IsProfessional`) - Ative apenas para uma conta de investidor profissional. Os instrumentos serão filtrados por `piAvailable` em vez de `retailAvailable`. A opção não concede permissão para negociar.

### Ordens e perfis

Para saldos, ordens e execuções próprias, use uma chave de API da OSL Hong Kong. Ordens limitadas e a mercado exigem `SPOT_TRADE`. Indique a quantidade em unidades do ativo base.

Ao carregar um perfil da OSL Global, o conector mantém o ID do perfil e deixa os dois campos de chaves vazios. Para acessar a conta, insira as chaves da OSL Hong Kong.

- `Key` - chave da API.
- `Secret` - segredo da API.
:::

[OSL HK API](https://osl.com/reference/introduction) · [REST v5](https://osl.com/reference/rest-v5-open-api) · [WebSocket v5](https://osl.com/reference/stream-subscrition-api) · [SPOT_TRADE](https://osl.com/reference/post_api-v5-order)
