# Swissquote FX/CFD FIX
[Русский](README_ru.md) | [中文](README_zh.md) | [Español](README_es.md) | [Deutsch](README_de.md) | [Português](README_pt.md) | [日本語](README_ja.md)

**Trade currencies and CFDs through a Swissquote FIX 4.4 session.**

:::cards
### Access for private traders

Swissquote offers FIX 4.4 to approved private traders. The Swiss site lists a minimum deposit of USD 50,000. Request FIX access, the instrument list and a demo session from the bank. Production requires an approved source IP.

### Session settings

Enter the assigned `Address` (host and port), `SenderCompId`, `TargetCompId`, `Login` and `Password`. The endpoint selects the environment. The demo flag alone cannot switch endpoints. Use a separate profile for each session. Keep TLS certificate checks enabled.

### Quotes and demo orders

Use the FX or CFD symbols enabled for your account, such as `EUR/USD@SWSQ` or `#DE40@SWSQ`. Check the best bid and ask, then test market and limit orders in the demo session. The local symbol list is indicative. For securities custody, choose Swissquote OpenWealth.
:::

[Swissquote FIX API](https://www.swissquote.com/en-ch/private/trade/platforms/forex-cfds/fix-api) · [FIX 4.4 PDF](https://library.swissquote.com/cdn/2958/ql/sqfx-fix-api-specification-v3-1.pdf)
