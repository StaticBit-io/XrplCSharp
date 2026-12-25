# Xahau explorer

A console program that reads ledgers of the Xahau network with the [`Xahau`](../../Xahau) library and reports
everything the library could not read.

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

`--help` lists all options. Ctrl+C ends the run with the summary of what was read so far. The exit code is 1 when
anything was unknown or unreadable, did not match or threw, and 2 for wrong options or no usable node.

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

## What is checked

| Checked | How |
| --- | --- |
| Every member of ledgers, transactions, metadata, affected nodes and hook data is known | strict mode |
| Every transaction and ledger object in them can be read | strict mode |
| Consecutive ledgers form a chain | `parent_hash` against the hash of the ledger before (`--step 1`) |
| The id of each transaction | computed from its bytes (`--binary`) |
| JSON and bytes say the same | every field of the transaction and its metadata, and what the classes read (`--binary`) |

Not checked: the hash of a ledger itself and the trees of its transactions and state, which the library does not
compute, and the signatures of the transactions.
