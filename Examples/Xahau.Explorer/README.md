# Xahau explorer

A console program that reads ledgers of the Xahau network with the [`Xahau`](../../Xahau) library in strict mode and
reports what the library does not know or cannot read in them.

It shows how to:

- connect with `XahauClient` and read ledgers with their transactions (`ledger` with `expand`);
- print transactions: type, sender, result, fee and delivered amount;
- read what hooks did (`HookExecutions`), which transactions they emitted (`HookEmissions`) and where an emitted
  transaction comes from (`EmitDetails`);
- read in strict mode: ask the client for the raw answer (`XahauRawJson`) and deserialize it with
  `XahauJsonOptions.CreateStrict`, which reports every member that no class has;
- treat a public node considerately: one request at a time, and longer pauses when the node says its limit is reached.

## Run

```bash
# The last 10 validated ledgers of mainnet
dotnet run --project Examples/Xahau.Explorer

# 1,000 consecutive ledgers
dotnet run --project Examples/Xahau.Explorer -- --from 20000000 --count 1000

# 1,000 ledgers spread over the whole history the node has, summary only
dotnet run --project Examples/Xahau.Explorer -- --spread --count 1000 --quiet

# The same ledgers as JSON and as bytes
dotnet run --project Examples/Xahau.Explorer -- --from 20000000 --count 100 --binary
```

`--help` lists all options. Ctrl+C ends the run with the summary of what was read so far.

| Exit code | Meaning |
| --- | --- |
| 0 | At least one ledger was read and nothing was found; also after Ctrl+C when nothing was found. |
| 1 | An unknown member or type, something unreadable, an answer without its ledger or transactions, a ledger that was not validated, a difference between JSON and bytes, a broken chain of parent hashes or an exception; or no ledger was read at all. |
| 2 | Wrong options, or no usable node: no connection, another network, no history. |

Ledgers that the node does not have are listed and are no error while others were read.

The public node limits how much a client may ask for, so long runs take a while.

## Output

```text
ledger 20000000 3D2DFAFBCE322BBBCCC4495CC26BE7FB596ADC2D75009BFA72446C00CF75F54E closed 2026-01-15T11:13:10Z with 323 transactions
  #4 Payment rGMTFYNn7SfAKnpCaZFPUqrZEr7CUbv1Xy tesSUCCESS fee 0.012782 XAH delivered 0.000001 XAH 1C535F58F5689EDDFB8657BF3A92E4E206F2D8FCBF6791E91BD89A91524B2A91
      hook of rmv53yu8Wid6kj6AC6NvmiwSXNxRa8vTH: ACCEPT, code 574 "./src/registry.c"
...
Summary
ledgers read: 20 of 20
ledgers the node does not have: none
parent hashes checked against the ledger before: 19
transactions: 4550
...
found: no unknown member or type, nothing unreadable, no mismatch, no exception
```

## Runs on mainnet

Commit `27b5fb38`, `wss://xahau.network`, 2026-12-25. Each run ended with exit code 0 and
`found: no unknown member or type, nothing unreadable, no mismatch, no exception`.

| Options | Ledgers | Transactions | First ledger hash | Last ledger hash |
| --- | --- | --- | --- | --- |
| `--from 20000000 --count 1000` | 20000000-20000999 | 79693 | `3D2DFAFB...75F54E` | `CE89212C...B50D0E` |
| `--from 1 --step 28090 --count 1000` | 1-28061911 | 58988 | `AEDC861F...728094` | `D0C14883...96619C` |
| `--from 20000000 --count 100 --binary` | 20000000-20000099 | 15509 | `3D2DFAFB...75F54E` | `56155F02...0D750D5C` |
| `--from 1 --step 283460 --count 100 --binary` | 1-28062541 | 6643 | `AEDC861F...728094` | `D967B451...4680AE` |

Ledger entry types that the metadata of these runs described: AccountRoot, Cron, DirectoryNode, EmittedTxn,
FeeSettings, Hook, HookDefinition, HookState, Offer, Oracle, Random, RippleState, Ticket, UNLReport, URIToken.

## What is checked

| Checked | How |
| --- | --- |
| Every member of the answers to `ledger` and `server_info` is known: ledger header, transactions, metadata, affected nodes, hook data | strict mode |
| Every transaction, its metadata and the fields of the ledger objects in it can be read, and their types have classes | strict mode |
| An answer has its ledger and transactions, and the ledger is validated | the program |
| Consecutive ledgers form a chain | `parent_hash` against the hash of the ledger before (`--step 1`) |
| The id of each transaction | computed from its bytes (`--binary`) |
| JSON and bytes say the same | every field of the transaction and its metadata, and what the classes read (`--binary`) |

In that comparison text has to be equal as it is. A 64-bit number is compared as a number (the node writes short hex,
the codec 16 digits), and so is the value of a token amount, with the exact equality of `XahauAmount`. `DeliverMax` is
the `Amount` of the bytes, and `delivered_amount` is only in the JSON.

Not checked: the hash of a ledger itself and the trees of its transactions and state, which the library does not
compute; the signatures of the transactions; what the node puts around a transaction, such as its date; the other
methods and the streams; and ledger objects other than those that metadata describes.
