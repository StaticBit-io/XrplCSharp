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
| `LICENSE.md` | `LICENSE.md` |

`Tools/XahauProtocol` makes `transactions.json`, `ledger-entries.json` and `inner-objects.json` from them. A unit test makes
the tables again and compares, which needs no network.

Do not edit the copies. `Tools/XahauProtocol update` replaces them together with the tables, and `table --check` compares them
with the pinned commit.
