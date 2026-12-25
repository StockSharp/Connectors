# Contributing to StockSharp Connectors

## STSH rewards

[![100 STSH for a bug fix, 500 STSH for an improvement, 1,000 STSH for a new connector](.github/stsh-rewards.svg)](https://stocksharp.com/en/stsh/)

We review merged pull requests for [StockSharp Coin (STSH)](https://stocksharp.com/en/stsh/) rewards.

### How to claim a reward

1. **Save your wallet address.** Add an address you control on the Base network to your [StockSharp profile](https://stocksharp.com/en/profile/).
2. **Send us the merged pull request.** Email [info@stocksharp.com](mailto:info@stocksharp.com) from your registered address. Include the pull request URL and a brief description of what changed.
3. **Receive STSH on Base.** Once we approve the reward, we send it to the address in your profile.

> [!IMPORTANT]
> Keep your wallet address out of the pull request. We will never ask for your private key or recovery phrase.

## Submitting a pull request

Open a pull request against `main` and list the checks you ran.

- **Fixing a connector?** Name the connector and link to the exchange documentation. Show the expected message or order state and include a focused test with sanitised exchange messages where possible.
- **Adding a connector?** Describe the markets and operations it supports and update its README.

Remove API keys, signatures and account identifiers from logs and test fixtures.
