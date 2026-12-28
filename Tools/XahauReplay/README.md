# XahauReplay

Computes past offers and payments of a Xahau network with `Xahau.Quotes`, each from the ledger before it, and
compares every public value of the quote with what the ledger recorded. It only reads: `ledger`, `ledger_entry`,
`book_offers`, `ledger_data`, `account_tx` and `tx`. No transaction is sent.

The prediction rests on the library alone: the market is loaded by the loader of the library, and nothing is taken
from the metadata of the transaction. The comparison is that of the stand tests,
`Tests/Xahau.Tests/QuoteComparison.cs`, and rests on the metadata alone. The prediction of a case is written to the
report before the metadata are read.

## Commands

```bash
dotnet build Tools/XahauReplay -c Release
XahauReplay crawl https://xahau.network <store>      # [--from <ledger>] [--account <address>]... [--pages <n>]
XahauReplay pick <store> plan.json                   # [--count 3000] [--seed <n>] | [--hashes <file>]
XahauReplay run <store> plan.json report.md          # [--node <url>] [--depth <offers>]
XahauReplay quality <store> 5000                     # [--node <url>]
XahauReplay sample <store> plan.json <folder>
```

| Command | What it does |
| --- | --- |
| `crawl` | Reads the history of accounts that trade, from ledger 23,980,101 on. Without `--account` it begins with the issuers of the largest books: the books that are traded in the first 200 ledgers, sized by `book_offers` at the first one. At most three pages of 200 for an account, 300 pages in all. |
| `pick` | Chooses the cases by class with a fixed seed, at most 5 % of one account. The same seed and store give the same plan. `--hashes` takes exactly the listed ones: a hash on each line, optionally with its ledger. |
| `run` | Loads, quotes, compares. A book is read to 20 offers, or to `--depth`, and further when a quote needs it, to 400. Stopped, it goes on where it was; a case that failed is tried again. |
| `quality` | The price of placed offers against the last 16 digits of their `BookDirectory`. |
| `sample` | Keeps the answers that the cases of a plan need in a folder, which is a store itself. |

A store is a folder of compressed JSON lines, one file for each ledger and one for the history of each account.
Nothing is asked twice. It remembers the address of the node in `node.txt`, and the newest ledger of its first crawl.

## The load on the node

One request at a time, at most five a second, with the user agent `ledger-replay-tool`. Each `slowDown`, `tooBusy`,
HTTP 429 or 503 halves the pace; after eight of them the run stops. Start it again later.

## What a run leaves out

By these reasons and no others, decided before the result of the engine is looked at:

| Reason | When |
| --- | --- |
| emitted by a hook | The transaction has `EmitDetails`. |
| touched before | A transaction earlier in its ledger touched an object that the market holds or was told is absent, or a directory or new offer of one of its books. The first of a ledger never is. |
| rules refused | The amendments of the ledger need behaviour that the library does not have. |
| no class for its fields, or refused by the wallet | A field is not kept by `OfferCreate` or `Payment`, the wallet would not sign it, or it has an `AccountTxnID`. |
| account has 5 % of the run | Of the plan's size, one case at least. |

A transaction that the library refuses to quote for another reason is `not quoted`; that is no reason to leave it out.

## The report

Each case has its prediction and then its outcome, one line of JSON each. The summary at the end counts the cases by
outcome, reason, code and class, the reservations and uncertain accounts, the requests of a quote and the offers of one
book that were taken, and lists the differences: those of quotes without a reservation first.

The exit code of `run` is 0 when no quote without a reservation differs, 1 when one does or a case is not quoted, and
2 when a case failed or the run stopped.
