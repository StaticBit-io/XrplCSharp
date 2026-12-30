# Plan of the replay run

`plan.json` was committed before the run, with no case of it run or compared with the ledger. What the run showed is in
`report-2026-12-30.md`.

| | |
| --- | --- |
| Date of the crawl | 28/12/2026 |
| Node | `https://xahau.network` |
| Span of the candidates | ledgers 23,989,150 to 28,117,685 (histories asked from 23,980,101 to 28,117,714) |
| Pages of histories | 400 (300, then 100) |
| Candidates | 19,486 |
| Cases | 4,500, for 3,000 compared (`keep`); seed 26122026, margin 70 % |

## Commands

```bash
XahauReplay crawl https://xahau.network <store> --pages 300
XahauReplay crawl https://xahau.network <store> --account <each line of accounts-token-pairs.txt> --pages 100
XahauReplay pick <store> plan.json --keep 3000
```

The first crawl began with the issuers of the largest of the 7 books traded in the 200 ledgers from 23,980,101 on. After
it, `token against token` had 160 cases of the 170 that the margin asks for. The second crawl read the 51 accounts that
appeared in an offer or a payment between two tokens which changed or removed an offer, and whose history was not read
yet.

## Shares

```text
4500 cases of 19486 candidates
  several offers: 463
  token against token: 170
  offer removed: 258
  payment through a book: 386
  token XRP: 170
  placed only: 2703
  failed with a tec: 619
  codes of tec: 6
  the account with the most cases: 149 of 4500
```

| Code of `tec` | Cases |
| --- | --- |
| `tecINSUF_RESERVE_OFFER` | 363 |
| `tecUNFUNDED_OFFER` | 138 |
| `tecPATH_PARTIAL` | 65 |
| `tecKILLED` | 34 |
| `tecPATH_DRY` | 18 |
| `tecNO_ISSUER` | 1 |

A case can be of several classes. Further classes, which no gate asks for: one offer 365, one owner at two prices 164,
two books 146, eight offers or more 67, cancels another 3, locked balance and ticket 0.

## What is short in the plan

No class of step 1 of task 5.2 is short in the plan. Two can end short after the cases that a run leaves out (a fifth to
two fifths):

- `token against token` and `token XRP` have 170 cases each; two fifths left out would leave 102.
- Five codes of `tec` have to be among the compared. Six are planned, one of them with a single case.

The share of an account is at most 150 cases (5 % of 3,000). The gate of the summary is 5 % of what was compared, which
is lower when fewer than 3,000 are compared; the five busiest accounts have 149, 138, 133, 132 and 130 planned cases.

## The run

```bash
XahauReplay run <store> plan.json report.md                        # depth 20
XahauReplay quality <store> 5000
XahauReplay crawl https://xahau.network <store> --account <address>... --each <n>   # after the run, for token pairs
```

A run that was stopped, or had failed cases, goes on with the same command and the same build.

One class ended short: `token against token`, 56 compared of the 100 that the gate asks for, and the gate is not
lowered. Further histories were read after the run; some are not read to their end, and the report says which and how far.
They gave 3 more cases, which are `plan-token-pairs.json` (committed before its run; `keep` 0, so no share of
accounts). All 3 were left out as touched before.

```bash
XahauReplay crawl https://xahau.network <store> --account <address>... --pages 1000 --each 200
XahauReplay run <store> plan-token-pairs.json report-token-pairs.md
XahauReplay run <store> <hashes plan of 100> report-depth50.md --depth 50          # see the report for the lists
```

## The sample of the unit tests

`Tests/Xahau.Engine.Tests/Fixtures/Replay/` holds 60 cases of the run with what the node answered for them
(`TestUReplaySample`). They were chosen among the cases that are `equal` in the `report.md` that `run` wrote for
`plan.json`. That file is not committed: to choose again, run the plan first. The cases are taken in the order of their
hashes where nothing else is said:

1. the two with the most offers of one book taken or removed, of two accounts. A third would put the folder above 3,000,000 bytes,
   and the next ones by that count are left to the rule below;
2. then, class by class, the rarest among the `equal` cases first and ties by name, until three of the chosen have the class, or all of it;
3. then one of each class in turn, in the same order, until there are 60.

Steps 2 and 3 take only cases whose quote made at most 60 requests, which keeps the folder small, and no account gets
more than four cases. The classes are those of `Classes.cs`, each code of `tec` one of them.

```bash
# hashes.txt: a hash and its ledger on each line
XahauReplay pick <store> sample-plan.json --hashes hashes.txt
XahauReplay sample <store> sample-plan.json <folder>
```

`sample` writes the answers and the plan into the folder. It asks no node: it takes them from the store alone. When a
change of what the loader asks makes the test fail, `run` the sample plan first, which asks the node and keeps the
answers in the store, and then `sample` into an empty folder:

```bash
XahauReplay run <store> Tests/Xahau.Engine.Tests/Fixtures/Replay/plan.json sample-report.md --node https://xahau.network
XahauReplay sample <store> Tests/Xahau.Engine.Tests/Fixtures/Replay/plan.json <folder>
```
