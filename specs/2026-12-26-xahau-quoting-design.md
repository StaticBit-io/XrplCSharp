# Prices and payments for Xahau without asking the node

Date: 2026-12-26. Status: **revision 5, after the trial of stage 0 and the review of the plan** (`plans/2026-12-26-xahau-quoting.md`).
Base: `feat/xahau` at f6e1e8f3. Feature branch: `feat/xahau-quoting`. It follows section 17 of
`2026-12-23-xahau-support-design.md`.
Node: `xahaud` 2026.12.7-release+4453 (`22678ca`), the pin in `Xahau/Protocol/source.json`. The engine is a port of `rippled` 3.5.0.
File references are paths in the repository of `xahaud` unless they begin with `Xrpl/` or `Xahau/`.

> **What changed after the reviews**
> - A quote says whether it is **exact**, in one place, and has a method that throws when it is not (section 6). The first draft spread that
>   over four properties that a program could forget.
> - The rules come from the same ledger as the market and cannot be passed in (section 5).
> - `XRP` is an ordinary token on Xahau, with books. The engine takes the code for the native currency (section 4).
> - Unknown amendments stop a calculation (section 5). What happens to the state after a transaction is defined (section 7).
> - A path finder of the library's own is not in the first version (section 9).
> - A trial that could overturn the design came before anything in `Xrpl` is touched (section 12).
>
> **What the trial showed**
> - The shared files compile into both libraries, and the public API of `Xrpl` stays equal.
> - Of 142 real transactions of mainnet the engine gives 141 to the last digit: result, offers, lines, balances. The other one was emitted by a hook, which this feature
>   leaves out; only a `Sequence` differs. With the arithmetic of the XRP Ledger 80 are equal.
> - The quality of 4,728 placed offers and 19 plans with 39 transactions on the stand are equal.
> - A used ticket and a cancelled offer free their reserve **before** the crossing. The port counts them afterwards (section 7).

> **What the review of the plan changed**
> - No property of a quote is a limit. What a sale can cost is a forecast, and the limit goes into the transaction (section 6).
> - A reservation is accepted for one account, and two kinds cannot be accepted at all (section 6).
> - Everything that was asked for and is unknown takes the exactness away, and a book loaded in part keeps its boundary after a transaction (section 6).
> - A transaction that may be too large for the ledger throws (section 7). Grants of hooks are a named limit (section 8).
> - The records of the node's own tests are no longer a condition; more cases on the stand and a larger replay take their place (section 10).

## 1. What users get

A bot or a wallet on Xahau answers these questions from one snapshot of the ledger, without a request for each:

1. What does this offer do in the next ledger: what is paid and received, which offers does it take, what is placed in the book?
2. What does this payment deliver and cost, with the paths it names?
3. What follows from it for the transaction after it?

For the XRP Ledger `Xrpl.Amounts` does this, equal to the node to the last digit. The goal is the same for Xahau.

**Success.** For a transaction whose quote is *exact* in the sense of section 6, the result code, the amounts, the final balances and the consumed,
changed and placed offers equal the ledger's, when nothing else that touches the same objects comes before it. The XAH balance and the owner count of
accounts that the quote names as uncertain are left out of that promise (section 8).

## 2. Goals, non-goals, anti-goals

**Goals:** exact results under the rules of that very ledger; one engine for both networks, so that a correction is made once; nothing changes for
users of the published `Xrpl`: no result, no name, no dependency.

**Non-goals:** running hooks; AMM, MPT, domains and credentials on Xahau, which the network does not have; a path finder; emitted transactions, which a
client cannot send; strategy or advice.

**Anti-goals:** a result that looks exact and is not; two copies of the engine that drift apart.

## 3. What differs from the XRP Ledger

The engines were compared file by file. The flow is the same: strands, steps, offer stream, removal of offers, self-crossing, `FillOrKill`, tick size,
transfer rates, `NoRipple` and freezes. These differences change a result:

| # | Difference | Where |
| --- | --- | --- |
| 1 | **Arithmetic of token amounts.** `fixUniversalNumber` is not enabled: digits beyond the sixteenth are cut, not rounded; a sum is aligned to the larger exponent before it is added, and one of 10 units or less becomes zero | `src/libxrpl/protocol/IOUAmount.cpp:67-172`, `STAmount.cpp:376-425,696-790,1160,1205-1275` |
| 2 | **Locked balances**: what escrows and channels lock on a trust line cannot be spent | `src/xrpld/ledger/detail/View.cpp:302-400` |
| 3 | **The native currency is XAH.** A token `XRP` is an ordinary one; the reserved code is `XAH` in any case | `include/xrpl/protocol/UintTypes.h` |
| 4 | **Hooks** can refuse, and can change reserves and balances around the engine (section 8) | `src/xrpld/app/tx/detail/Transactor.cpp:2020-2090,2296-2323` |
| 5 | `OfferID` cancels an offer by its id; some result codes have other names | `src/xrpld/app/tx/detail/CreateOffer.cpp:73-90,175-197` |

Difference 1 is frequent: of 627 offers placed on mainnet the two ways give another quality for 227, and the ledger has the old one in every case.

## 4. One engine, shared as source

**Decision.** The files of `Xrpl/Amounts` that do not touch a client are compiled into both assemblies: into `Xrpl` with their present public types, into
`Xahau` as internal types behind a public API of its own. The files stay where they are; `Xahau.csproj` links them. No assembly references the other.

| Considered | For | Against |
| --- | --- | --- |
| **Shared source** (chosen) | one engine; `Xrpl` keeps its binary interface and gets no dependency; `Xahau` is free in its API | the code is in both assemblies; a change for one network is tested for both and raises the version of both |
| A shared package | the usual form | public types such as `XrplAmount` and `DexSnapshot` have members that name the client and models of `Xrpl` and cannot be forwarded: a break, or façades over a second set of types and one more public package to keep compatible |
| A package `Xahau.Quotes` on top of both libraries | no split, no second copy | everybody who quotes on Xahau installs and loads `Xrpl`; locks and the old arithmetic become public members of `Xrpl` or need friend access and an exact version |
| Only the arithmetic shared, or a copy | `Xrpl` is hardly touched | 9,000 lines of flow twice, to be kept equal by hand |

**Seams.** Each has one implementation per library:

| Seam | Contents |
| --- | --- |
| Currency | `Xahau` hands every token code to the engine as 40 hex digits, since `USD` and its digits are the same currency, and gives results back in the form of the input. So the text `XRP` inside the engine can only mean the native asset, and its marker stays. What differs is the code that is reserved, and that a path element `XAH` becomes the marker |
| Asset | the pair of currency and issuer: `Xahau` has an internal type of the same full name as `Xrpl`'s `Common.IssuedCurrency`, which the shared files and public signatures of `Xrpl` use |
| Transactions | plain records for an offer and a payment, with flags and path elements; the public overloads that take models stay in files that only `Xrpl` compiles |
| Ids | of offers and credentials; MPT ids |
| Rules not given | `Xrpl` uses the newest rules, as published. In `Xahau` it throws: a forgotten argument inside the engine must not mean the rules of another network |

**Rules for shared files.** Besides `Xrpl/Amounts` they are `LedgerRules`, `AmmFormulas` and `AssetRounding` of `Xrpl/Sugar`. Apart from `IssuedCurrency` they name no type of
a client or of the models of either library. The only `#if` is the one for the visibility of a type; what
differs between the networks is a rule at run time. They have `#nullable disable`, and both projects the same `LangVersion`. The shared files are listed with their paths in one MSBuild file, and a test
fails when a file of `Xrpl/Amounts` is neither in it nor marked as belonging to `Xrpl` alone. What the engine gets for Xahau, such as the lock of a trust line, is `internal` in
`Xrpl`. A change of a shared file raises the version of both
packages, and the check of the release counts the links.

**What must not change in `Xrpl`:** the public API, every result, the behaviour without rules, and its cost (section 10).

## 5. Rules

The rules are those of the `Amendments` entry in the ledger of the market, which decides about the ledger after it (`src/xrpld/ledger/detail/ReadView.cpp:70-89`).
`XahauMarket.LoadAsync` reads that entry by the same ledger hash as everything else. **It takes no rules from the caller**: a program that kept them for a
week would get wrong prices on the day an amendment is enabled. The method `feature` names no ledger and is not used.
`XahauMarket.Rules` shows them, with the amendments that have a majority, so that a program can see a change coming.

Three new rules of the engine: the arithmetic of amounts from before `fixUniversalNumber`; that locked balances are withheld (`PaychanAndEscrowForTokens`); and,
always on Xahau, that the debits of a line are kept for each layer and added like the node adds them, since the order shows where digits are cut or rounded. The first is separate from the rounding of `Number`: the node cuts amounts and still rounds a `Number` to nearest. Under the rules of the XRP Ledger all are off.

The library has a table of every amendment of the pinned release, made from its `features.macro`, since `source.json` lacks those that the release does not
support, `AMM` among them. A test checks it against both, and against a reviewed list of the files of the node that ask for each:

| Class | Example | What a market does |
| --- | --- | --- |
| does not touch offers and payments | `URIToken`; `MPTokensV1`, which only a payment **of** an MPT asks for | nothing |
| the engine has it as a rule | `fixUniversalNumber`, `fixReducedOffersV2` | follows it |
| the engine assumes it on | `FlowCross`, `fixReducedOffersV1` | refuses when it is off, unless it is retired |
| the engine cannot do it | `AMM` | refuses when it is on |
| not supported by the pinned release | `MPTokensV1`, `JsonTx` | enabled, treated like one that is not in the table: only a later release can enable it, and nobody has read its code |
| not in the table | a future one | refuses, unless the caller accepts this amendment by its id |

Refusing means `XahauQuoteUnsupportedException` from `LoadAsync`, before the books are read, naming the amendment. There is no switch that accepts all
unknown ones. The release watch reports a new amendment before it can be enabled.

A node can also have amendments preset in its configuration, which no ledger shows. That is a matter of private stands and is documented.

## 6. Public API

Namespace `Xahau.Quotes`. Amounts are `XahauAmount`, transactions the records that the wallet signs.

```csharp
XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);      // one validated ledger, its rules included
XahauAmount largest = market.LargestTakerGets(limit);                   // the limit is in the transaction, transfer fees included
if (largest < draft.TakerGets) draft = atMyPrice(largest);             // the same price: TakerPays goes down in proportion
OfferCreate offer = await client.Autofill(draft, options);              // Fee and Sequence decide about the result
XahauOfferQuote quote = market.Quote(offer).RequireSuccess();           // throws unless it is exact and tesSUCCESS
await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);
```

| Type | Role |
| --- | --- |
| `XahauMarket` | an immutable state of accounts, lines and offers at one ledger. `LoadAsync` takes one or more transactions, so that a plan of several can be quoted, and a ledger, by default the last validated one |
| `XahauOfferQuote`, `XahauPaymentQuote` | the result, for the transaction in `Transaction`: what was quoted is what has to be sent |
| `XahauQuality` | the price of an offer in one book as the ledger orders it. It belongs to the ordered pair of assets: a comparison with another book, the opposite one included, throws |

**A quote has**

- `EngineResult`, worked out without hooks, and `IsApplied`: whether the ledger takes the transaction (`tes`, `tec`) or not (`tem`, `tef`, `ter`, `tel`). A `tec` is applied and is no success.
- `RestsOn`: the transactions before this one in the plan. The quote holds only if all of them are applied.
- `Spent` and `Received`, for offers and payments alike; `null` unless the result is `tesSUCCESS`, and zero for an offer that is only placed. `Spent` is what leaves the balance of the sender, transfer fees included and
  the `Fee` apart. For an offer `ForecastTotal` adds what the rest that is placed would cost if it were taken whole at the transfer rate of
  this ledger. **It is a forecast and no limit:** against another counterparty the same offer costs another fee, and an issuer can change its rate.
- **`TakerGets` is no limit either**, the transfer fee of the issuer comes on top. `XahauMarket.LargestTakerGets(total)` gives the largest one that keeps the
  sender within `total` at the rate of this ledger, however often the offer is taken in part.
- `Placed`: the rest in the book, or `null`, also when the result is not known. `IsFilled`: whether the offer exchanged all it was for, `TakerPays` received whole or, with `tfSell`,
  `TakerGets` given whole. It is `false` when the rest was dropped: the funds ran out, the tick size rounded it to zero, or there was no reserve to place it. Neither has to do with exactness.
- the consumed, changed and removed offers with the reason, and the final balances and lines, not only their differences. A line is from the side of its low account, with the other
  account as issuer of the amounts, and `SeenBy` gives the side of the other one.
- **`Reservations`**: the reasons that the library knows of why the ledger may differ, empty when it knows none; that is no promise. `RequireExact()` returns the quote or throws
  `XahauQuoteNotExactException` with the list; `RequireSuccess()` asks for `tesSUCCESS` too, and all examples use it; it passes also for a partial success and for an offer that is only placed. Both take what the caller accepts, **for one named account
  each**: `XahauAccepted.RefusalBy(account)` and `ReserveChangeBy(account)`. An account with a hook of its own has `HookCanRefuse` on every quote, and what it risks there is
  a fee; the hook of an unknown destination is another matter. `NotEnoughLoaded` and `StateNotExact` can never be accepted.
- `UncertainAccounts`: whose XAH balance and owner count can end differently (section 8), and `AcceptedAmendments`. They are information and no reservation.

| Reservation | When |
| --- | --- |
| `NotEnoughLoaded` | anything that was asked for, by the checks before the engine, by the engine or for the hooks, is neither there nor proven absent: an account, a line, a ticket, the offer to cancel, a preauthorization, a hook or its definition, or what lies behind the loaded part of a book. The result can then be anything, also another code; `EngineResult` is `null` and there are no amounts. `LoadedPart` has what the loaded part gives, for a program that shows it to a person |
| `HookCanRefuse` | a hook of the sender or the destination listens to this transaction; with the accounts |
| `HookCanChangeReserve` | such a hook, and a decision or an amount after it rests on the XAH or the owner count of its account. Whether they would change is not worked out |
| `StateNotExact` | the quote follows another one that a hook could refuse or change, also when the caller accepted that; or its result, or whether its fee can be paid, rests on the XAH balance or the owner count of an account that was uncertain there |

**`client.QuoteAsync(transactions)`** does it in one call, for one transaction or for a plan of several in one ledger: it loads, quotes one after the other, and loads more of the same
ledger while `NotEnoughLoaded` stands and a limit is not reached. The plan goes on also after a failure, so `RequireSuccess` is called on each step. A plan that succeeds in every step is still no promise that the ledger takes all of it: each step can land alone.

**The boundary of a book.** What was loaded of a book ends at the quality of its last loaded offer. That boundary stays through every `After`. An offer that a plan places
behind it, or at the same quality, is not the next one after the loaded part: what was not read stands before it, and a walk that gets there has `NotEnoughLoaded`.

**What it needs from the transaction.** The rules of the wallet are checked first and throw as they do there. `Fee` and `Sequence` or `TicketSequence` have to be
there when it is quoted, not when a market is loaded: the fee lowers what can be spent, the number makes the id of the offer. A missing one is an `ArgumentException` that names it. A
number that does not fit the state gives the result of the node: `tefPAST_SEQ`, or `terPRE_SEQ` when a transaction of the account is still on its way.

**Sending a plan.** `SubmitAndWait` waits for a ledger, so the second transaction would miss the one that the plan is about. The guide shows `Submit` for each, in order, and
`WaitForOutcome` for all afterwards.

**The guide begins with what a quote is not.** It is about the ledger after the loaded one. Another transaction can come first, and a transaction with 20 ledgers to
live can meet other books. Protection is in the transaction: for a payment `Amount` without `tfPartialPayment` and `SendMax`, which delivers all or
nothing; for an offer its price, `tfFillOrKill` or `tfImmediateOrCancel`, and `LargestTakerGets` when the total is limited. A smaller `TakerGets` alone is another price: `TakerPays` goes with it.
A bot has at most one order for one purpose on its way: as long as the outcome of a transaction is not final it does not send the next, whatever the new quote says. The guide has a sample that
keeps the record of the submission across ledgers and restarts.

`XahauAmount` gets an order for amounts of the same asset. A comparison with another asset or with `null` throws: `quote.Spent > limit` must not be `false` because there is no
amount.

**Loading**

- The hash of the ledger is resolved first and named in every request. An answer for another ledger, or for another object than asked, ends the load.
- **An object is there, proven absent, or unknown.** `entryNotFound` for that ledger proves absence; an error, a limit or a missing answer does not. What
  is proven absent gives the result of the node, a payment that makes an account for example. An error ends the load with an exception; what the limits of the caller leave unread is
  unknown and gives `NotEnoughLoaded`.
- `book_offers` gives at most 100 offers. Beyond, the directory of the book is read, as `DexSnapshotLoader` does. Raw amounts and `BookDirectory` are used and
  never `taker_gets_funded`, which the node computes with other arithmetic.
- A limit for requests at the same time and for the depth, 50 offers of a book by default, and cancellation. In the trial 8 of 142 transactions touched 20 or more offers, none 50.

## 7. Before and after the engine

**Before.** In this order, as in `applySteps.cpp:141-176` and `Transactor.cpp`: whether number or ticket, `LastLedgerSequence` and fee are valid; `preclaim` on the untouched state;
hooks of the sender and the destination; the sequence or the ticket is used; the fee is taken; the engine.

- What `preclaim` refuses with a `tec` is decided before any hook runs, so that such a quote has no reservation about hooks, and before the ticket is used: an account that sells XAH,
  stands at its reserve and uses a ticket gets `tecUNFUNDED_OFFER`.
- The fee is gone when the engine asks what can be spent. The reserve for placing an offer compares the balance **before** the fee with the owner count **after**
  ticket and hooks (`CreateOffer.cpp:1230-1248`). A used ticket, and an offer
  that is cancelled by this transaction, free their owner reserve before the crossing, so that a sender near the reserve can spend more XAH. `rippled` 3.5.0 has the same
  order in its sources and the port has not. That is a fault of `Xrpl.Amounts`, which is tried on the `rippled` stand and corrected there on its own, before stage 1.
- An offer is expired when its time is not later than the close time of the parent, which for the next ledger is the close time of the loaded one.

**After.** `quote.After` is the market for the next transaction:

| Result | State |
| --- | --- |
| `tesSUCCESS` | everything the transaction did |
| `tecKILLED` | fee and number are used, and up to 1,000 offers that were found unfunded or expired are removed (`Transactor.cpp:2420-2510`) |
| any other `tec` | fee and number are used, nothing else: an unfunded offer that was found stays |
| `tem`, `tef`, `ter`, `tel` | unchanged |
| not known | there is no `After`: reading it throws |

**`Spent` and `Received`.** When an offer of the sender's own is taken in the transaction, they are what the transaction as a whole paid and got,
as if the offer were somebody else's: what the own offer gave and got is in `Offers`, and the final balances in `Accounts` and `Lines` show the
net. `ForecastTotal` follows from `Spent`. A zero where something was exchanged would mislead a program that compares it with a limit or between
routes.

**Too large.** A transaction that changes more than 5,200 ledger objects gets `tecOVERSIZE` (`include/xrpl/protocol/Protocol.h:54`), and so does one
whose metadata are longer than 918,744 bytes (`ledger/detail/ApplyStateTable.cpp:334-344`). The bound on objects does not cover the bytes: a
changed line counts as one object and is several hundred bytes. So the bytes have a bound of their own, and a quote throws above either one. Pages of directories count, which a market does not
have, so the size cannot be told exactly. A quote computes an upper bound; above 5,200 it throws `XahauQuoteUnsupportedException`. That is at about 400 offers taken by one
transaction; the largest in the trial took 43. `tecOVERSIZE` is never predicted.

After **any** `tec` the offer that `OfferSequence` or `OfferID` names is still there: it is not cancelled. The guide says so, since a bot that replaces its offers would believe
otherwise.

`After` is no validated ledger. It has `Base`, the ledger it began from, and `Applied`, the transactions since. Rules and time stay those of the next ledger: a
plan is about several transactions in **one** ledger. `NextSequence` of an account can be read from it, since `Autofill` gives unsent transactions the same number.

The guide says how the node orders the transactions of one account, by sequence and then by ticket, and that a plan with tickets cannot rely on the order after a
`tec`.

## 8. Hooks

A hook cannot change amounts, paths or offers of the transaction. A hook of the sender, or of the destination of a payment, can refuse it with
`tecHOOK_REJECTED`, and can write state before the engine runs, which changes the owner count of its account. That matters for spending XAH near the reserve
**and** for placing an offer near it.

- Which hooks listen is calculated for the transaction, with the precedence of the node: the mask by direction on the installed hook, its `HookOn`, the two of the
  `HookDefinition`, else every type but `SetHook` (`src/xrpld/app/hook/detail/applyHook.cpp:852-868`). So the definitions are loaded too.
- Hooks that need a name in the transaction (`NamedHooks`, not enabled) count as listening, which is the safe side.
- **Hooks after the engine** belong to the accounts at either end of a trust line that the transaction makes or changes, also one whose balance ends as it began: the node names both (`ledger/detail/ApplyViewBase.cpp:283-296`). A line that is deleted names neither (`Transactor.cpp:2739-2742`, `ApplyViewBase.cpp:201-204`). If they collect, the node takes their fee from their own XAH in the same
  transaction, and their state can change their owner count. An account can collect only with `lsfTshCollect`, which the market has read already; only then are its hooks read. If
  one listens and collects, the account is in `UncertainAccounts`. So is a sender or destination whose hook listens, since it can write state before the engine and once more after it.
- **What is not looked at:** an account can grant the hook of another one the right to write its state (`HookGrants`). A hook of the sender or the destination can so change the owner count of a
  third account, for example of an offer owner near its reserve, before the engine runs. Nobody can tell from the ledger whether a hook does this, and the documentation of a quote says so. When it
  happens before the engine, `HookCanRefuse` stands, but it names the account of the hook and not the third one; after the engine nobody is named.
- A quote gives the result without hooks and has the reservation. For certainty about one transaction there is `simulate`, which runs them; for the second of a plan
  there is nothing.

## 9. Paths

The library quotes the paths that a payment names, and default paths. Where they come from is up to the caller: `ripple_path_find` gives them, computed with
other arithmetic than a transaction uses, so the quote and not the answer of the node is what the payment does. `client.QuotePathsAsync(payment)` does
the two steps: it asks the node and quotes each alternative on one market. `BestFullDelivery` is the cheapest exact one that delivers the whole amount; partial deliveries are listed and
not ranked, since which of them is best only the caller knows. A token is paid with a `SendMax`, unless the sender is its issuer: without one any
of the sender's tokens of the code pays, one for one, so that only the number is limited and not the price. When the full deliveries pay with tokens of different issuers, as a
`SendMax` in the sender's own name allows, none is the best. A way that the library cannot quote, as one too large for a ledger, is listed with the
reason in `Unquoted` and takes nothing from the others; what stands in the way of all of them ends the call.

A path finder of the library's own is a later feature. The present one calculates as outside a transaction, has the table of
shapes of `rippled`, and the order of candidates in `xahaud` cannot be repeated for certain. Its files stay with `Xrpl`.

## 10. Proof

**Nothing changes for `Xrpl`**, at every pull request: its recorded vectors, unit and stand tests; package validation; a new program, on the pattern of
`Tools/CodecCompare`, that runs the **engine** of the published package and of the new build on the same inputs and compares results, removed offers with
their reasons and the state afterwards, against a pinned version, with a list of the exact differences that a correction made; at most 1 KiB and 16 bytes for each offer of the book more allocated for each call, the growth with the offers being there because one new field in an object that is made for each offer taken costs about 12 bytes an offer, while the growth that the limit has to catch was 132 bytes. For time the two builds run in turn, ten times, three for calls above a second, after each cell has been run once unmeasured, and a cell over its limit is measured again; the limit is set above the
noise that the published build has against itself.

**Xahau equals the node:**

| What | How | Finds |
| --- | --- | --- |
| Arithmetic | vectors from the functions of `xahaud`, with `fixUniversalNumber` off and on | a wrong digit in one operation |
| Engine | the cases of `PayStrand_test` and `TheoreticalQuality_test`, which call functions, as unit tests; the scenarios of `CrossingLimits_test` and `ReducedOffer_test` on the stand, about 60 large cases, by hand, before a release and when the pin moves | wrong order of operations, wrongly removed offers, codes |
| Stand | predict, submit, compare offers, lines and final balances with the metadata: rounding, locks from both sides, transfer fees, bridges, tick size, flags, `OfferID`, deposit authorization, tickets, fee and reserve at the edge, `tecKILLED` and another `tec` with an unfunded offer and with an offer to cancel, the token `XRP`, freezes, authorization and `NoRipple`, two and three transactions in one ledger, hooks that accept, write state, refuse and collect | what the sources did not show |
| Mainnet, quality | `BookDirectory` of 5,000 placed offers | a wrong division |
| Mainnet, replay | 3,000 transactions, see below | what nobody thought of |

**The replay.** The state is that of the ledger before. A transaction counts only if no earlier one of its ledger touched an object **or a book directory that the market
holds**; the first of a ledger always counts. It contains transactions that crossed, that were placed without crossing, and that failed with a `tec`. At least 100 each: several
offers in one crossing, token against token, an unfunded offer removed, a payment through a book, a book of the token `XRP`; no account has more than 5%. Transactions that
hooks emitted are left out and counted. **Transfer fees, tickets and locked balances are too rare on mainnet** (0, 0 and 1 of 142 in the trial) and are proven on the stand, which has
a table for each of them. The rules are those of that ledger.

**Compared are the public members of a quote,** each with what the metadata say, among them what the sender spends and what each owner pays and receives; what metadata do not have, such as the
reason of a removal, has a fixed value in its case. Transactions that no ledger takes are compared by their code and an unchanged state, and those with a hook by how they differ.

**Optional.** A test build of the node that writes down what its own tests do would add whole transactions with `fixUniversalNumber` on, which neither stand nor mainnet has today. Until then that
state is proven by the vectors, and by the use of the same code in `Xrpl`. Such a build takes hours; no stage waits for it.

The replay runs by hand, at a considerate pace; a sample is recorded and runs in CI. At most 5% of its quotes may have a reservation: an engine that always refuses must not pass. **No difference is accepted** among quotes that call themselves exact, but for what grants of hooks write (section 8). The classes that are
left out are fixed before the run and not after it.

**The proof is tested.** Rounding, transfer fee, expiry, a lost lock, a missing rollback, a forgotten boundary, an unknown object taken for an absent one and the amounts of the public quote are broken on purpose, one at a time, and the tests have to fail.

The stand has `fixUniversalNumber` off, like mainnet; a test checks it.

## 11. Watching the sources

These files join `.ci-config/xahau-watched-sources.txt`, with full paths and with their headers, at stage 1 and not at the end: the flow, its steps and the trust lines of `src/xrpld/app/paths` (not the AMM files), `src/xrpld/ledger/detail/View.cpp`, `ReadView.cpp`,
`PaymentSandbox.cpp`, `src/libxrpl/protocol/IOUAmount.cpp`, `STAmount.cpp`, `Quality.cpp`, `Number`, `CreateOffer.cpp`, `OfferStream.cpp`, `BookTip.cpp`, `CanonicalTXSet.cpp`; `Transactor.cpp`,
`Payment.cpp` and `applyHook.cpp` are there already. The check that a cited file is watched also reads the shared files.

## 12. Stages

| | Stage | Done when |
| --- | --- | --- |
| 0 | Trial in copies that were thrown away | **done**, see the top |
| 1 | The program that compares engines; then the split of `Xrpl` along the seams, and the links | nothing changed in `Xrpl` |
| 2 | Rules and the table of amendments; the old arithmetic | vectors equal |
| 3 | Debits for each layer; locks; native currency; `OfferID`; what a result rested on | unit tests of each, `Xrpl` unchanged |
| 4 | Loader and public API | stand equal, tickets, hooks and plans included |
| 5 | Replay | section 10 |
| 6 | Guide with compiled samples, `QuotePathsAsync`, `CHANGES.md` | documentation compiled by CI |

Tests of the engine for Xahau live in a project that references `Xahau` alone, because the shared types have the same names in both libraries.

Each stage is one or more pull requests into `feat/xahau-quoting`, each with an independent review. The branch goes to `dev` as one pull request after the support
of Xahau itself.

## 13. Risks

| Risk | Answer |
| --- | --- |
| A change for Xahau alters a result of `Xrpl` | new behaviour only behind rules that are off there; the comparison of engines at every step |
| A field of a line or an account is lost when the state is copied | a test that sets every property and compares after each copy |
| An error that is the same in both nodes' comparison | stand and replay compare with the ledger, not with sources |
| An amendment is enabled while a program runs | rules are part of each market; what the engine cannot do refuses |
| `RequireExact` refuses so often that programs avoid it, for example in books of accounts with hooks | the replay counts how often each reservation stands; the limit is in section 10. In a first look at six books, owners with any hook were rare near the price and up to a fifth further down |
| A bot sends the same order again while the first is on its way | the guide and its sample wait for a final outcome first; a stand test delays the inclusion |
| AMM comes to Xahau | refused from the first ledger on; the code is in the shared files already, so it is a stage of its own |
