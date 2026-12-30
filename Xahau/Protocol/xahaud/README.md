# Sources of xahaud

The files in this folder are copies from [Xahau/xahaud](https://github.com/Xahau/xahaud) at the commit that
`../source.json` names. They are under the terms in `LICENSE.md`, which is a copy too.

| Copy | Path in the repository of xahaud |
| --- | --- |
| `transactions.macro` | `include/xrpl/protocol/detail/transactions.macro` |
| `TxFormats.cpp` | `src/libxrpl/protocol/TxFormats.cpp` |
| `TxFlags.h` | `include/xrpl/protocol/TxFlags.h` |
| `LedgerFormats.h` | `include/xrpl/protocol/LedgerFormats.h` |
| `ledger_entries.macro` | `include/xrpl/protocol/detail/ledger_entries.macro` |
| `LedgerFormats.cpp` | `src/libxrpl/protocol/LedgerFormats.cpp` |
| `InnerObjectFormats.cpp` | `src/libxrpl/protocol/InnerObjectFormats.cpp` |
| `features.macro` | `include/xrpl/protocol/detail/features.macro` |
| `LICENSE.md` | `LICENSE.md` |

`Tools/XahauProtocol` makes `transactions.json`, `ledger-entries.json` and `inner-objects.json` from them. A unit test makes
the tables again and compares, which needs no network.

`../amendments.json` lists every amendment of `features.macro` with the files of the node, among those that offers and payments
go through, that ask for it. Those files are not copied: `table` reads them from the pinned commit. What an amendment means for
a quote is written by hand in `Xahau/Engine/AmendmentClasses.cs`, and a unit test is red while one has no class, or while
the files that ask for it are not those of `Tests/Xahau.Engine.Tests/ReviewedAskedIn.txt`. CI does not check `askedIn` against
the node, since that takes the sources of the pinned commit; the weekly definitions watch does, with `table --check`.

Do not edit the copies. `Tools/XahauProtocol update` replaces them together with the tables, and `table --check` compares them
with the pinned commit.
