# Reading a DEX market

A console app that reads one XRP/token market of the XRP Ledger DEX three ways:

1. The best offers selling the token for XRP (`book_offers`), counting only what each owner can fund (`taker_gets_funded` / `taker_pays_funded`).
2. The candle of the last validated ledger (`book_changes`): open, high, low, close and volumes.
3. The candles of the next ledgers as they validate (the `book_changes` stream).

The logic is in [`DexMarketReader.cs`](DexMarketReader.cs); [`Program.cs`](Program.cs) prints the results. The [Utilities guide](../../DocFx/Utilities-Guide.md#reading-a-dex-market) explains each step.

## Run

```bash
dotnet run
```

By default it reads XRP/RLUSD on mainnet through `wss://s1.ripple.com/`. Environment variables change that:

| Variable | Default | Meaning |
|----------|---------|---------|
| `RIPPLED_WS` | `wss://s1.ripple.com/` | WebSocket URL of the node. Some public proxies, such as `xrplcluster.com`, refuse the `book_changes` stream. |
| `TOKEN` | `RLUSD` | A three-character code, a name of up to 20 characters, or 40 hex digits. |
| `ISSUER` | `rMxCKbEDwqr76QuheSUMdEGf4B9xJ8m5De` | The token's issuer. |
| `DOMAIN_ID` | none | A permissioned domain to read instead of the open DEX. |
| `LEDGERS` | `3` | How many validated ledgers to watch. |

The project is part of `XrplCSharp.sln`, so CI builds it with the rest of the solution. It is not run in CI, because it reads a public node.
