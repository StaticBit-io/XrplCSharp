# Xahau

A C# library for the Xahau network: a WebSocket client (`XahauClient`), signing (`XahauWallet`) and models of the
transactions and ledger objects of Xahau. It targets .NET 10 and .NET 11.

```bash
dotnet add package Xahau
```

The network is always named: `XahauNetwork.Mainnet` (21337) or `XahauNetwork.Testnet` (21338).

A first payment, the table of what is supported and what is not are in the
[README of the repository](https://github.com/StaticBit-io/XrplCSharp#xahau).

## Prices and payments

`Xahau.Quotes` says what an offer or a payment will do before it is sent. Start with the
[guide](https://staticbit-io.github.io/XrplCSharp/Xahau-Quotes-Guide.html).

## Before you send real money

- A node's first answer is preliminary. Use `SubmitAndWait`, and store the record that `XahauSubmitOptions.RecordWith`
  gives you. After an unknown outcome do not send again: find out with `WaitForOutcome`.
- Two equal payments that are filled in at the same moment are one transaction. The second call gets a
  `XahauDuplicateTransactionException` and submits nothing, while the first may be paying. Wait for the outcome of the first
  before you pay again, also when the node refused it: it can still be applied.
- XRP burned on the XRP Ledger is **not** credited as XAH.
- A payment channel claim names no network. Use different keys for channels on different networks.
- A purchase of a URI token pays the whole `Amount`. A check is cashed once. `Remit` ignores trust line limits. Hooks can
  reject a transaction.

## Next to the `Xrpl` package

`Xahau` and [`Xrpl`](https://www.nuget.org/packages/Xrpl) do not depend on each other, and one application can use
both. The lowest `Xrpl` version that can stand next to `Xahau` is **11.34.0**. An earlier one declares types that are
now in `Xrpl.Core`, and code that uses one of them does not compile (`CS0433`, or `CS0121` for an extension method). NuGet
cannot express this rule, so it does not warn: update `Xrpl` together with adding `Xahau`.

## Examples

A wallet, a bot and an explorer are in
[`Examples`](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples).
