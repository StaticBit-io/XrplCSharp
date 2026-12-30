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
XahauReplay crawl https://xahau.network <store>      # [--from <ledger>] [--account <address>]... [--pages <n>] [--each <n>]
XahauReplay pick <store> plan.json                   # [--keep 3000] [--count <n>] [--margin 70] [--seed <n>] | [--hashes <file>]
XahauReplay run <store> plan.json report.md          # [--node <url>] [--depth <offers>]
XahauReplay quality <store> 5000                     # [--node <url>]
XahauReplay sample <store> plan.json <folder>
```

| Command | What it does |
| --- | --- |
| `crawl` | Reads the history of accounts that trade, from ledger 23,980,101 on. Without `--account` it begins with the issuers of the largest books: the books that are traded in the first 200 ledgers, sized by `book_offers` at the first one. At most three pages of 200 for an account, 300 pages in all. With `--each` only the named accounts are read, each to that many pages. |
| `pick` | Chooses the cases by class with a fixed seed, none that a hook emitted. `--keep` is how many the run is to compare: a class gets a thirtieth of it and `--margin` percent more, an account at most 5 % of it. `--count` is how many the plan lists, those that will be left out included; by default one and a half times `--keep`. It prints every class with its count, `SHORT` or `ABOVE 5 %`. The same store and options give the same plan, which records them. `--hashes` takes exactly the listed ones: a hash on each line, optionally with its ledger. |
| `run` | Loads, quotes, compares. A book is read to 20 offers, or to `--depth`, and further when a quote needs it, to 400. Stopped, it goes on where it was; a case that failed is tried again. A report of another plan, depth or build is refused (exit code 2). |
| `quality` | The price of placed offers against the last 16 digits of their `BookDirectory`. |
| `sample` | Keeps the answers that the cases of a plan need in a folder, which is a store itself. No share of accounts; unless every case is equal or differs, nothing is written and the exit code is 2. |

A store is a folder of compressed JSON lines, one file for each ledger and one for the history of each account.
Nothing is asked twice. It remembers the address of the node in `node.txt`, and the newest ledger of its first crawl.

## The load on the node

One request at a time, at most one a second, with the user agent `ledger-replay-tool`. Each `slowDown`, `tooBusy`,
HTTP 429 or 503 halves the pace, and 200 answers in a row without one take the last halving back. With eight halvings not
taken back the run stops. Start it again later.

## What a run leaves out

By these reasons and no others, decided before the result of the engine is looked at:

| Reason | When |
| --- | --- |
| emitted by a hook | The transaction has `EmitDetails`. |
| touched before | A transaction earlier in its ledger touched an object that the market holds or was told is absent, or a directory or new offer of one of its books. The first of a ledger never is. One exception, below. |
| rules refused | The amendments of the ledger need behaviour that the library does not have. |
| no class for its fields, or refused by the wallet | A field is not kept by `OfferCreate` or `Payment`, the wallet would not sign it, or it has an `AccountTxnID`. |
| account has 5 % of the run | Of `keep` of the plan, one case at least; counted in the order of the plan, before the quote is made. A sample has no share. |

`FeeSettings` of Xahau counts the accounts, so each account that is made changes it, while a quote reads its
reserves alone. A change of it leaves a case untouched when the node is modified, its final fields have the four
reserve members as the loaded object has them, and nothing but `AccountCount` is among its previous fields.

A transaction that the library refuses to quote for another reason is `not quoted`; that is no reason to leave it out.

## The report

It begins with what it is a report of: the SHA-256 of the plan, its seed, the depth, and the module version ids of
`Xahau` (which holds the engine), `Xrpl.Core`, `Xrpl.BinaryCodec` and the tool. Each case then has its prediction,
reservations included, and its outcome, one line of JSON each.

| Outcome | Meaning |
| --- | --- |
| equal, differs | Quoted and compared. |
| no result | Not enough was loaded: nothing to compare. Counted with the reservations, never under a code or class. |
| left out | By one of the reasons above. Those of the library's check and of refused rules are listed one by one. |
| not quoted | The library refused for another reason. |
| failed | The case could not be run; it is tried again. |

The summary counts the cases, and ends with its gates:

- no difference among quotes without a reservation;
- reservations at most 5 %, quotes without a result included;
- no failed and no unquoted case;
- no case refused by the wallet: each such transaction was taken by the ledger, so a person has to judge it;
- something was compared;
- at least 100 compared cases of each class, those that failed with a `tec` included, and five codes of `tec`;
- no account above 5 % of the compared.

A run by `--hashes` has no gates for classes and shares. The exit code of `run` is 0 when every gate is met, 1 when
one is not, and 2 when a case failed or the run stopped.

The crawl sizes a book by `book_offers`, which gives at most 100 offers: larger books count as equal.
