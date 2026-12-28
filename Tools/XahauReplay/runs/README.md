# Plan of the replay run

`plan.json` is committed before the run. No case of it has been run or compared with the ledger.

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

## What is short

No class of step 1 of task 5.2 is short in the plan. Two can end short after the cases that a run leaves out (a fifth to
two fifths):

- `token against token` and `token XRP` have 170 cases each; two fifths left out would leave 102.
- Five codes of `tec` have to be among the compared. Six are planned, one of them with a single case.

The share of an account is at most 150 cases (5 % of 3,000). The gate of the summary is 5 % of what was compared, which
is lower when fewer than 3,000 are compared; the five busiest accounts have 149, 138, 133, 132 and 130 planned cases.
