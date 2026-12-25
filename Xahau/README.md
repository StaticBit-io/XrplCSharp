# Xahau

A C# library for the Xahau network: a WebSocket client (`XahauClient`), signing (`XahauWallet`) and models of the
transactions and ledger objects of Xahau. It targets .NET 10 and .NET 11.

```bash
dotnet add package Xahau
```

The network is always named: `XahauNetwork.Mainnet` (21337) or `XahauNetwork.Testnet` (21338).

## Next to the `Xrpl` package

`Xahau` and [`Xrpl`](https://www.nuget.org/packages/Xrpl) do not depend on each other, and one application can use
both. The lowest `Xrpl` version that can stand next to `Xahau` is **11.34.0**. An earlier one declares types that are
now in `Xrpl.Core`, and code that uses one of them does not compile (`CS0433`, or `CS0121` for an extension method). NuGet
cannot express this rule, so it does not warn: update `Xrpl` together with adding `Xahau`.

## Examples

A wallet, a bot and an explorer are in
[`Examples`](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples).
