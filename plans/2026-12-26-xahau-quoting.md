# Prices and payments for Xahau: implementation plan

**Goal:** A bot or a wallet on Xahau learns from one snapshot of the ledger what an offer or a payment will do, to the last digit, or learns that this cannot be said.

**Architecture:** The engine of `Xrpl/Amounts` is compiled into `Xahau` too, from the same files, as internal types. What differs between the networks is a rule at run time or a seam with one implementation per library. `Xahau.Quotes` is a public layer of its own on top: loader, quotes, reservations.

**Tech stack:** .NET 10/11, MSTest, Docker, GitHub Actions; C++ and Python only for the vectors.

**Specification:** `specs/2026-12-26-xahau-quoting-design.md`, revision 5. "Section 6" below means a section of it. It decides wherever this plan is silent.

**Before the start:** the correction of `Xrpl.Amounts` for the reserve of a used ticket and a cancelled offer is merged by its own pull request and is in `feat/xahau-quoting`. No task repeats it.

## How a task is handed out

An engineer gets the text of his task, everything in this plan before "Stage 1", the decisions at the end, and the sections of the specification that the task names. Inputs that are not in the repository come with the task as files; the task names them under **Given**. They are descriptions of what was tried and are never copied unread.

Each task names the files that it **owns**. While it is open nobody else changes them. A task that needs a change in a file of another one asks for it there.

## Constraints for every task

- Branch from `feat/xahau-quoting`, one pull request per task into it, conventional commits in English, an independent review before the merge.
- **Nothing changes for `Xrpl`:** no public name, no result, no dependency, behaviour without rules included. Limits for memory and time: task 1.1. No test of `Tests/Xrpl.Tests` is changed to make it pass.
- `Xrpl` and `Xahau` never reference each other. No `InternalsVisibleTo` between them.
- Shared files: no type of a client or a model but `Common.IssuedCurrency`; `#nullable disable`; the only `#if` is `XAHAU_ENGINE`, and only for the visibility of a type. New members for Xahau are `internal`.
- New behaviour of the engine stands behind a rule that is off for the XRP Ledger, or behind an object that is `null` there. New state is one object for each evaluation or snapshot, not a field in every line, view or offer.
- Node: `xahaud` `2026.12.7-release+4453`, commit `22678ca`. The engine is ported from `rippled` 3.5.0. Rules come from the sources at these places, not from memory; cite file and line in the code. A cited file has to be in `.ci-config/xahau-watched-sources.txt`.
- Public API: exactly the signatures in "Public API" below. A task that needs another one changes this plan in the same pull request.
- A quote that is wrong is worse than none. Where a task finds a case that it cannot decide, the quote gets a reservation or throws.
- **A test that names a type of the engine stands in `Tests/Xahau.Engine.Tests`,** which references `Xahau` alone. `Tests/Xahau.Tests` references both libraries, where these names are ambiguous; it has the tests of the public API and of the stand.
- Test classes begin with `TestU` or `TestI`. MSTest `Assert` only. Explicit types instead of `var`; comments in English that say why.
- A new stand test raises the number in `.ci-config/xahau-expected-tests.txt`.

| Gate | Command |
| --- | --- |
| **unit** | `dotnet test --settings test.runsettings --filter "TestU"` |
| **stand** | `docker compose -f .ci-config/docker-compose.xahau.yml up -d --build`, then `dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI&TestCategory!=Large"` |
| **compare** | `bash .ci-config/compare-engines.sh` (task 1.1) |
| **packages** | `bash .ci-config/release-dry-run.sh` and the CI job `compatibility` |

## Review focus

Ways in which a user can be hurt that are easy to miss. Each has a test in the task named.

1. **A plan whose first transaction a hook can refuse.** The user accepts the refusal for the first quote. The second rests on something that may not happen: `StateNotExact`, whatever it read, and nobody can accept that. Task 4.4.
2. **A market that is minutes old.** A program loads once and quotes in a loop. Each quote names the ledger it is about in `ForLedger`, and a transaction whose `LastLedgerSequence` is before that ledger gives `tefMAX_LEDGER`. Task 4.3.
3. **An issuer that froze the token or did not authorize the holder.** Code and amounts are those of the ledger. Task 4.5, group E.
4. **A partial success** is `tesSUCCESS` and passes `RequireSuccess`. `IsDeliveredInFull` and `IsFilled` are `false`, and the documentation says so. Task 4.3.
5. **One currency in two spellings,** `USD` and its 40 digits, in one transaction or across a plan, is one asset. Task 3.2.
6. **An order that is still on its way.** A bot that quotes again in the next ledger must not send a second one. Task 6.2, with a stand test of a delayed inclusion.

## Tasks and order

| Task | Waits for | Beside |
| --- | --- | --- |
| 1.1 Compare engines | | |
| 1.2 Split inside `Xrpl` | 1.1 | |
| 1.3 Links and test project | 1.2 | |
| 1.4 Versions, release checks, watched sources | 1.3 | 2.1 |
| 2.1 Amendments and rules | 1.3 | 1.4 |
| 2.2 Vectors and the old arithmetic | 2.1 | 4.1 |
| 3.1 Debits by layer and locks | 2.2 | 4.1 |
| 3.2 Currency, orders, codes | 3.1 | 4.1 |
| 3.3 What a result rested on | 3.2 | 4.1 |
| 4.1 Public values | 2.1 | 2.2, stage 3 |
| 4.2 Loader | 3.3, 4.1 | |
| 4.3 Quotes and `After` | 4.2 | |
| 4.4 Hooks, reservations, `QuoteAsync` | 4.3 | |
| 4.5 Stand: comparison, amounts and rules | 4.4 | 6.1 |
| 4.6 Stand: reserve, tickets, plans, hooks | 4.5 | 5.1, 6.1 |
| 4.7 The proof is tested | 4.6 | 5.1 |
| 5.1 Replay tool | 4.5 | 4.6, 6.1 |
| 5.2 The run and its sample | 4.6, 5.1 | 6.1, 6.2 |
| 6.1 `QuotePathsAsync` | 4.4 | 4.5, 5.1 |
| 6.2 Guide and samples | 4.6, 6.1 | 5.2 |
| 6.3 Closing | all but 5.3 | |
| 5.3 Records of the node's own tests, **optional** | 4.4 | anything; nothing waits for it |

---

# Public API

Namespace `Xahau.Quotes`. A `null` that is not explained means "not known".

```csharp
/// The state of accounts, lines and offers at one validated ledger. Immutable; quotes on it may run side by side.
public sealed class XahauMarket
{
    /// Loads what the transactions can touch. They need neither Fee nor a number yet. Only offers and payments.
    public static Task<XahauMarket> LoadAsync(IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);

    /// The validated ledger that was loaded, also on a market that follows a quote.
    public XahauMarketLedger Base { get; }
    /// The ledger that quotes on this market are about: the one after Base.
    public uint ForLedger { get; }
    /// The amendments of Base, which decide about ForLedger.
    public XahauMarketRules Rules { get; }
    /// The transactions quoted since Base, in their order. When it is not empty, this state is in no ledger.
    public IReadOnlyList<XahauTransaction> Applied { get; }
    /// The next Sequence of a loaded account, counting Applied. ArgumentException for an account that was not loaded.
    public uint NextSequence(string account);
    /// What the account holds, locked amounts included; zero without a line; null when it was not loaded.
    /// Not what can be spent. NextSequence does not know transactions that are on their way.
    public XahauAmount? BalanceOf(string account, XahauIssue asset);
    /// The price at which the ledger would order this offer, tick size included.
    /// InvalidOperationException when an issuer, and so its tick size, is not known.
    public XahauQuality QualityOf(OfferCreate offer);
    /// The largest TakerGets of an offer that takes no more than total from its sender, transfer fees included, however
    /// often it is taken in part. At the transfer rate of Base: a later change of the rate is not covered. XAH as it is.
    /// Changing TakerGets alone changes the price unless TakerPays is changed in proportion; for a price limit use the
    /// smaller of this and one's own TakerGets. InvalidOperationException when the issuer was not loaded.
    public XahauAmount LargestTakerGets(XahauAmount total);

    public XahauOfferQuote Quote(OfferCreate offer);
    public XahauPaymentQuote Quote(Payment payment);
    public XahauQuote Quote(XahauTransaction transaction);
}

/// Built by the library only, as are the other records below with properties alone.
public sealed record XahauMarketLedger { public uint Index { get; } public string Hash { get; } public DateTimeOffset CloseTime { get; } }

public sealed record XahauMarketOptions
{
    /// The validated ledger to load; null for the last one. A name other than "validated" is an ArgumentException.
    public XahauLedgerSpecifier? Ledger { get; init; }
    /// Offers read of each book, 1 to 400.
    public int BookDepth { get; init; } = 50;
    /// How deep QuoteAsync may go when the first depth was not enough, BookDepth to 400.
    public int MaxBookDepth { get; init; } = 400;
    /// Requests at the same time, 1 to 16.
    public int MaxParallelRequests { get; init; } = 4;
    /// Requests in all, 1 and up. What is missing when they are used up is unknown.
    public int MaxRequests { get; init; } = 5_000;
    /// Ids of amendments that the library does not know, or that its release does not support, and that the caller
    /// takes responsibility for.
    public IReadOnlyCollection<string> AcceptedAmendments { get; init; } = [];
}

public sealed class XahauMarketRules
{
    public IReadOnlyList<XahauMarketAmendment> Enabled { get; }
    /// Those that have a majority and will be enabled if they keep it.
    public IReadOnlyList<XahauMarketAmendment> Majorities { get; }
}

/// Name is null and IsSupported false for one the library does not know; IsSupported is false too for one that its
/// release does not support, and for one whose behaviour it does not have. MajoritySince is set in Majorities only.
public sealed record XahauMarketAmendment(string Id, string? Name, bool IsSupported, DateTimeOffset? MajoritySince);

/// What a transaction would do in ForLedger.
public abstract class XahauQuote
{
    /// The transaction that was quoted: send exactly this one.
    public abstract XahauTransaction Transaction { get; }
    public uint ForLedger { get; }
    /// The transactions before this one that it rests on, those of Applied: it holds only if all of them are applied.
    public IReadOnlyList<XahauTransaction> RestsOn { get; }
    /// The code of the node as far as the library works it out, without hooks; null when not enough was loaded.
    public string? EngineResult { get; }
    /// Whether a ledger takes it (tes, tec) and charges the fee; null when EngineResult is. True also for a tec.
    public bool? IsApplied { get; }
    /// What leaves the sender's balance, transfer fees included, without Fee; null unless the result is tesSUCCESS,
    /// zero for an offer that is only placed. No limit: a placed rest costs on top.
    public XahauAmount? Spent { get; }
    /// What the sender of an offer, or the destination of a payment, receives; null unless tesSUCCESS.
    public XahauAmount? Received { get; }
    /// Offers that were taken, changed or removed, in the order of the ledger object id.
    public IReadOnlyList<XahauQuotedOffer> Offers { get; }
    /// Accounts whose XAH, owner count or number changes, with the values worked out without hooks: see
    /// UncertainAccounts.
    public IReadOnlyList<XahauQuotedAccount> Accounts { get; }
    /// Lines that change, are made or deleted, with the final balances.
    public IReadOnlyList<XahauQuotedLine> Lines { get; }

    /// The reasons that the library knows of why the ledger may differ; empty when it knows none. That is no promise:
    /// another transaction can come first, and the market can be old.
    public IReadOnlyList<XahauReservation> Reservations { get; }
    /// Accounts whose XAH and owner count can end differently because of hooks. No reservation.
    public IReadOnlyList<string> UncertainAccounts { get; }
    /// Amendments that were accepted by id and are enabled. No reservation.
    public IReadOnlyList<string> AcceptedAmendments { get; }
    /// What the loaded part gives, only with NotEnoughLoaded: to show to a person, never to act on.
    public XahauLoadedPart? LoadedPart { get; }

    /// This quote, or XahauQuoteNotExactException when a reservation is left that is not accepted here.
    public abstract XahauQuote RequireExact(params XahauAccepted[] accepted);
    /// RequireExact, and XahauQuoteNotSuccessfulException when the result is not tesSUCCESS.
    /// A partial success passes: see IsFilled and IsDeliveredInFull. So does an offer that was only placed.
    /// Call it before sending: a quote protects nothing, the limits in the transaction do.
    public abstract XahauQuote RequireSuccess(params XahauAccepted[] accepted);

    /// The market for the next transaction of the same ledger, also after a failure: call RequireSuccess on each step.
    /// InvalidOperationException when the result is not known.
    public XahauMarket After { get; }
}

public sealed class XahauOfferQuote : XahauQuote
{
    public override OfferCreate Transaction { get; }
    /// A forecast: Spent, and what the placed rest would cost if it were taken whole at today's transfer rate, without Fee.
    /// Null unless tesSUCCESS. Nothing holds the ledger to it. See XahauMarket.LargestTakerGets.
    public XahauAmount? ForecastTotal { get; }
    /// The rest in the book; null when nothing is placed, and when the result is not known.
    public XahauPlacedOffer? Placed { get; }
    /// Whether it exchanged all it was for: TakerPays received whole or, with tfSell, TakerGets given whole. False also
    /// when the rest was dropped. Null unless tesSUCCESS.
    public bool? IsFilled { get; }
    public override XahauOfferQuote RequireExact(params XahauAccepted[] accepted);
    public override XahauOfferQuote RequireSuccess(params XahauAccepted[] accepted);
}

public sealed class XahauPaymentQuote : XahauQuote
{
    public override Payment Transaction { get; }
    /// Whether Amount arrives whole; false for a partial payment that delivers less; null unless tesSUCCESS.
    public bool? IsDeliveredInFull { get; }
    public override XahauPaymentQuote RequireExact(params XahauAccepted[] accepted);
    public override XahauPaymentQuote RequireSuccess(params XahauAccepted[] accepted);
}

public enum XahauReservationKind { NotEnoughLoaded, HookCanRefuse, HookCanChangeReserve, StateNotExact }

/// Accounts: whose hook, or whose state. Detail: a sentence for a log, which names no account.
/// The enums XahauReservationKind and XahauOfferChange can get values; an unknown one is not to be ignored.
public sealed record XahauReservation
{
    public XahauReservationKind Kind { get; }
    public IReadOnlyList<string> Accounts { get; }
    public string Detail { get; }
}

/// What a caller takes on himself, for one account whose hook he knows. There is nothing for NotEnoughLoaded and
/// StateNotExact: they cannot be accepted.
public sealed record XahauAccepted
{
    /// The hook of this account can refuse the transaction, which costs the fee. A classic address or an X-address.
    public static XahauAccepted RefusalBy(string account);
    /// The hook of this account can change its reserve, so that amounts and result can differ.
    public static XahauAccepted ReserveChangeBy(string account);
}

public sealed record XahauLoadedPart { public string EngineResult { get; } public XahauAmount? Spent { get; } public XahauAmount? Received { get; } }

public enum XahauOfferChange { Taken, TakenInPart, Unfunded, Expired, Empty, DeepFrozen, TooSmall, Unauthorized, SelfCrossed, Cancelled }

/// TakerPays and TakerGets are what is left, null when the offer is gone; Paid and Received are the owner's part.
public sealed record XahauQuotedOffer
{
    public string OfferId { get; }
    public string Owner { get; }
    public XahauOfferChange Change { get; }
    public XahauAmount? TakerPays { get; }
    public XahauAmount? TakerGets { get; }
    public XahauAmount Received { get; }
    public XahauAmount Paid { get; }
}

public sealed record XahauPlacedOffer
{
    public string OfferId { get; }
    public XahauAmount TakerPays { get; }
    public XahauAmount TakerGets { get; }
    public XahauQuality Quality { get; }
}

public sealed record XahauQuotedAccount
{
    public string Account { get; }
    public bool IsNew { get; }
    public XahauAmount BalanceBefore { get; }
    public XahauAmount Balance { get; }
    public uint OwnerCount { get; }
    public uint Sequence { get; }
}

/// The balances are as Account sees its own: amounts with Peer as issuer, positive when Account holds the token. In a
/// quote Account is the low account of the ledger object. Balance is null when the line is deleted, BalanceBefore when
/// it is new.
public sealed record XahauQuotedLine
{
    public string Account { get; }
    public string Peer { get; }
    public string Currency { get; }
    public XahauAmount? BalanceBefore { get; }
    public XahauAmount? Balance { get; }
    /// From the side of one of the two accounts; ArgumentException for another one.
    public XahauQuotedLine SeenBy(string account);
}

/// The price of an offer in one book as the ledger orders it. A smaller Value is better for who takes the offer.
/// Value is never 0, which is no price and would pass for the best one: ArgumentOutOfRangeException.
/// Value is encoded, not the price: only IsBetterThan compares it.
public sealed record XahauQuality(ulong Value, XahauIssue TakerPays, XahauIssue TakerGets)
{
    /// From the last 16 digits of a BookDirectory of this book.
    public static XahauQuality FromBookDirectory(string bookDirectory, XahauIssue takerPays, XahauIssue takerGets);
    /// ArgumentException for the quality of another book, the opposite one included.
    public bool IsBetterThan(XahauQuality other);
}

public static class XahauQuoting
{
    /// Loads and quotes, and loads deeper at the same ledger while that helps and the limits allow it.
    public static Task<XahauOfferQuote> QuoteAsync(this IXahauClient client, OfferCreate offer,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
    public static Task<XahauPaymentQuote> QuoteAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
    /// A plan for one ledger, each on the state after the one before. The list ends at the first quote without an After.
    /// That every step succeeds here does not mean that the ledger takes all of them or none.
    public static Task<IReadOnlyList<XahauQuote>> QuoteAsync(this IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
    /// Asks the node for paths and quotes each answer, and the default path, on one market. (Task 6.1)
    public static Task<XahauPathQuotes> QuotePathsAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
}

/// Alternatives share the same offers: they cannot be added up. (Task 6.1)
public sealed class XahauPathQuotes
{
    public XahauMarket Market { get; }
    /// The default path first, then in the order of the node. Not ranked.
    public IReadOnlyList<XahauPaymentQuote> Quotes { get; }
    /// The ways that have no quote, with the reason. One of them can be better than every one in Quotes.
    public IReadOnlyList<XahauUnquotedPath> Unquoted { get; }
    /// The one with the smallest Spent among those without a reservation that deliver Amount whole; null when there is none.
    /// Partial deliveries are never chosen: which of them is best is up to the caller. Null too when those deliveries do
    /// not all pay with the token of one issuer (step 2 of 6.1).
    public XahauPaymentQuote? BestFullDelivery { get; }
}

/// A way of a payment without a quote. Error: XahauQuoteUnsupportedException, or XahauTransactionException when the
/// wallet would not sign what the node proposed. (Task 6.1)
public sealed class XahauUnquotedPath
{
    public Payment Transaction { get; }
    public XrplException Error { get; }
}
```

Exceptions, all derived from `XrplException`:

| Type | Members | Thrown by |
| --- | --- | --- |
| `XahauQuoteUnsupportedException` | `IReadOnlyList<XahauMarketAmendment> Amendments`, empty for a transaction | `LoadAsync` for amendments (section 5); `Quote` for `AccountTxnId`, for a transaction that may be too large for one ledger entry of metadata (section 7), and where the engine gives `tecINTERNAL` |
| `XahauQuoteNotExactException` | `XahauQuote Quote`, `IReadOnlyList<XahauReservation> Reservations`, those that were not accepted | `RequireExact`, `RequireSuccess` |
| `XahauQuoteNotSuccessfulException` | `XahauQuote Quote`, `string EngineResult` | `RequireSuccess` |
| `XahauMarketLoadException` | `string? Command` | an answer for another ledger or object, or for a ledger that is not validated |

`ArgumentException` that names the field: `Fee` missing, `Sequence` and `TicketSequence` both missing. `XahauTransactionException`: what the wallet would not sign. `XahauAmount` (existing) gets `<`, `>`, `<=`, `>=`: `ArgumentNullException` for `null`, `ArgumentException` for another asset. It has no `IComparable`: amounts of different assets have no order.

What a quote is built with is checked: values that contradict each other are an `InvalidOperationException`. A success has `Spent`, `Received`, and `IsFilled` and `ForecastTotal` or `IsDeliveredInFull`; nothing else has them. What no ledger takes has no offers, accounts or lines.

### Three programs

The API is checked against them. They are methods of `Tests/Xahau.Tests/QuoteSamples.cs` and run on the stand: 1 and 2 from task 4.1 on, 3 from 6.1 on.

```csharp
// 1. Buy at one's own price with a limit for everything that it can cost. The limit is in the transaction, not in the
//    quote. atMyPrice(gets) is the offer at the price of the draft that gives this much.
XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
XahauAmount largest = market.LargestTakerGets(limit);
if (largest < draft.TakerGets)
    draft = atMyPrice(largest);
OfferCreate offer = await client.Autofill(draft, options);
XahauOfferQuote quote = market.Quote(offer).RequireSuccess();
await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);

// 2. Replace two offers of one's own in one ledger. Each can land without the other.
OfferCreate bid = await client.Autofill(newBid with { OfferSequence = oldBid }, options);
OfferCreate ask = await client.Autofill(newAsk with { OfferSequence = oldAsk, Sequence = bid.Sequence + 1 }, options);
IReadOnlyList<XahauQuote> plan = await client.QuoteAsync([bid, ask]);
foreach (XahauQuote step in plan)
    step.RequireSuccess();
List<XahauSubmitResult> sent = [];
foreach (XahauQuote step in plan)
    sent.Add(await client.Submit(step.Transaction, wallet, submitOptions));
foreach (XahauSubmitResult one in sent)
    await client.WaitForOutcome(one.Pending);

// 3. Deliver an exact amount for the least, whatever the path.
Payment payment = await client.Autofill(order with { SendMax = limit }, options);
XahauPathQuotes paths = await client.QuotePathsAsync(payment);
if (paths.BestFullDelivery is { } best)
    await client.SubmitAndWait(best.Transaction, wallet, submitOptions);
```

The compiled form of program 2 also settles what was sent when a submission in the middle throws; the guide explains it (task 6.2).

---

# Stage 1. One engine in two libraries

### Task 1.1: The program that compares engines

**Owns:** `Tools/EngineCompare/` (`EngineCompare.csproj`, `Program.cs`, `Worlds.cs`, `ResultText.cs`); `.ci-config/compare-engines.sh`, `engine-reference.txt`, `engine-expected-differences.jsonl`; for this task `.github/workflows/dotnet.test.yml`, `release-watch.yml`.
**Reads:** sections 4 and 10.
**Produces:** the CI job `engine-compare` and the gate **compare**. The project follows `Tools/CodecCompare`: `-p:PublishedXrpl=<version>` takes the package, `-p:EngineRoot=<checkout>` the sources. It uses public API only, because the same program is built against both.

```text
EngineCompare run <seed> <cases> <results.tsv> [--threads n]   one line per case: id, SHA-256 of the generated input, result text
EngineCompare counts <results.tsv>                             cases by class, code, removal reason
EngineCompare alloc <results.tsv>
EngineCompare bench <times.tsv>
```

- [ ] **Step 1:** In `dotnet.test.yml` add `feat/xahau-quoting` to `on.push.branches` and `on.pull_request.branches`, and to the condition `github.base_ref == 'release'` of `integration-shard`, `integration-xahau`, `release-dry-run` and `integration`. Task 6.3 takes it out.
- [ ] **Step 2:** `Worlds.cs` makes inputs from `new Random(seed)` alone. 20,000 cases, each with a snapshot, two transactions, the second on `SnapshotAfter` of the first, and a rule set. The hash covers what was generated: the snapshot, both transactions and the rules, never the state that the engine made.

| Class | Share | Contents |
| --- | --- | --- |
| `offer` | 30 % | one or two books, 1 to 60 offers, tick sizes, transfer rates 0 to 100 %, every combination of the four flags, expired, unfunded and own offers |
| `bridge` | 15 % | token against token with both books to XRP |
| `pay` | 25 % | default path and 1 to 4 paths, `tfNoDirectRipple`, `SendMax`, `DeliverMin`, partial, limit quality, direct XRP, a new destination, deposit authorization, a fee that another account pays |
| `lines` | 10 % | freezes, `RequireAuth`, `NoRipple`, `QualityIn/Out`, limits at the edge |
| `amm`, `mpt`, `domain` | 5 % each | pools beside books, MPT books, domain and hybrid offers, a payment in a domain and with `CredentialIDs` |
| `reserve` | 5 % | senders within three reserves of nothing, tickets, an offer to cancel |

  Rule sets, in turn: none given (`null`), the newest, those of XRPL mainnet, all off. Beside the cases, 100,000 calls of the public arithmetic (`XrplAmountMath`, `XrplQuality`, `OfferCrossing.MulRatio`, `LedgerAmountGrid`) and 500 of `PathFinding` on the worlds of `pay`.
- [ ] **Step 3:** The inputs have to reach the engine. `counts` fails below these floors: `tesSUCCESS` 8,000; each of `tecKILLED`, `tecUNFUNDED_OFFER`, `tecINSUF_RESERVE_OFFER`, `tecPATH_PARTIAL`, `tecPATH_DRY`, `tecFROZEN`, `tecNO_AUTH`, `tecEXPIRED`, `tecUNFUNDED_PAYMENT`, `tecNO_PERMISSION`, `tecNO_DST_INSUF_XRP` 50; each `OfferRemovalReason` 50; two or more offers in one crossing 4,000; a second transaction whose result differs from the one it has on the first snapshot 2,000. The counts are printed in CI.
- [ ] **Step 4:** `ResultText` writes everything public of a result with invariant culture, amounts as mantissa and exponent: code, paid, received or delivered, placed rest, offers with reason and filled parts, pools, balance changes, lines, MPTokens, fills, passes, `NeedsDeeperBooks`, and the whole of `SnapshotAfter`. An exception is its type name. With `--threads 8` the file is the same as with one.
- [ ] **Step 5:** `engine-reference.txt` has the version of `Xrpl` that is compared with and the SHA-512 of its package: the newest on nuget.org when the task starts. A job of `release-watch.yml` opens a pull request when a newer one is published, and that request empties the list of expected differences. The script builds both sides outside the repository, each from its own copy.
- [ ] **Step 6:** `engine-expected-differences.jsonl` has for each case that may differ its id, a reason, and **the exact text of every field before and after**. A case not in it, a field not in it, another value, and an entry that no longer differs are all errors. It starts with the cases of `reserve` that the correction before this feature changed.
- [ ] **Step 7:** Memory and time, over this matrix: books of 10, 100 and 1,000 offers; taken whole; all at one price and each at its own; a warm call, a call on a fresh snapshot, reading `SnapshotAfter`.

| What | Measured | Limit against the reference |
| --- | --- | --- |
| allocation | median of 101 calls after 200, `GC.GetAllocatedBytesForCurrentThread`; one call where it takes over a second | 1,024 bytes and 16 for each offer of the cell more: one new field in an object made for each offer taken costs about 12 bytes an offer, the fault to catch cost 132 |
| retained | managed heap after 100 times `SnapshotAfter` of the last, all kept | 25,600 bytes more |
| time | reference, new, reference again, in turns, each cell warmed first; ten rounds, three for the books of 1,000 offers; medians; a cell over the limit is measured once more | over both times: the larger of 5 %, 15 % for reading `SnapshotAfter`, and twice the difference of the two reference runs |

  Allocation runs always. Time runs in CI when a pull request changes a file of the engine, and by hand when it fails, on a quiet machine, before anybody changes the limit.
- [ ] **Step 8:** The job runs on pull requests and in the merge queue and is in `needs` of `integration`, so that it stays after this feature.
- [ ] **Step 9:** Show that it finds something, in throwaway commits: `MulRatio` rounded the other way; two removal reasons swapped; one further wrong balance in a case that is in the list of expected differences. All three have to fail and name the case. Links in the pull request.
- [ ] **Step 10:** Commit `test(amounts): compare the engine with the published one`.

**Gate:** `engine-compare` is green on the unchanged engine in less than twelve minutes, and red in the three runs of step 9.

### Task 1.2: The split inside `Xrpl`

**Owns:** `Xrpl/Amounts/**`, `Xrpl/Sugar/LedgerRules.cs`, `AmmFormulas.cs`, `AssetRounding.cs`, and the new `Xrpl/Amounts/XrplAmount.Currency.cs`, `Dex/OfferCreateCrossing.Models.cs`, `Dex/PaymentFlow.Models.cs`, `Dex/DexIds.cs`, `Xrpl/Sugar/LedgerRules.Node.cs`; `Tests/Xrpl.Tests/Sugar/TestULedgerRulesCopies.cs`.
**Reads:** section 4. **Given:** `trial-1.patch`, `trial-1-report.md`. Every hunk is made anew against the present code, and each difference from the patch is explained in the pull request.
**Produces,** all `internal`, in the namespaces of today:

```csharp
partial class OfferCreateCrossing
{
    internal sealed class Order { /* Account, TakerPays, TakerGets, Fee, FeePayer, OfferOrderFlags Flags, Sequence, OfferSequence, TicketSequence, Expiration, DomainId */ }
    internal static OfferCrossingResult Run(DexSnapshot snapshot, Order order, LedgerRules rules);
}
[Flags] internal enum OfferOrderFlags : uint { Passive = 0x00010000, ImmediateOrCancel = 0x00020000, FillOrKill = 0x00040000, Sell = 0x00080000, Hybrid = 0x00100000 }
partial class PaymentFlow
{
    internal sealed class PaymentOrder { /* Account, Destination, DestinationTag, Amount, SendMax, DeliverMin, PartialPayment, LimitQuality, DefaultPaths, Paths, Fee, FeePayer, Sequence, TicketSequence, DomainID, CredentialIDs */ }
    internal static PaymentFlowResult Run(DexSnapshot snapshot, PaymentOrder order, LedgerRules rules);
}
internal static class DexIds { string Offer(string account, uint sequence); string Credential(string subject, string issuer, string typeHex); string MptIssuer(string mptIssuanceId); }
partial class LedgerRules { internal static LedgerRules WhenNotGiven(); }   // new LedgerRules() in Xrpl
```

- [ ] **Step 1:** Members that name a client or a model move to the partial files: `FromCurrency`, `AssetOf`, `ToCurrency`; `FromNodeAsync`, `FromFeatures`; both `Cross`; `Evaluate`, `Paths`. The type documentation goes with them. `PathFinding.cs` keeps its call of `OutsideOfTransaction`.
- [ ] **Step 2:** Every `?? new LedgerRules()` in the files that task 1.3 shares becomes `?? LedgerRules.WhenNotGiven()`, `rules ??=` too.
- [ ] **Step 3:** `LedgerRules.WithMPTokensV2` uses a private copy constructor and an object initializer, since `MemberwiseClone` cannot be followed by setting an init-only property. The test sets every instance field to a value that is not its default, and compares after `WithMPTokensV2`, `WithRounding` and `OutsideOfTransaction`.
- [ ] **Step 4:** Eleven `cref` in shared documentation name members that only `Xrpl` has. Each gets a `#pragma warning disable CS1574` of its own with the reason.
- [ ] **Step 5:** Commit `refactor(amounts): take the client out of the engine`.

**Gate:** **unit**, **compare** with no new entry in the list, the job `compatibility`, and strict API comparison (`Microsoft.DotNet.ApiCompat.Tool`, attributes and parameter names) of `Xrpl.dll` before and after: no difference. The XML documentation of public members is the same text.

### Task 1.3: Links and the test project

**Owns:** `Xrpl.Engine.Shared.props`, `Xahau/Engine/Common.cs`, `EngineSeams.cs`, `Xahau/Xahau.csproj`, `Xrpl/Xrpl.csproj`, `XrplCSharp.sln`, the first lines and type declarations of the shared files, `.ci-config/check-packages.py`; `Tests/Xahau.Engine.Tests/` (project, `TestUEngineLinks.cs`, `PublicTypes.txt`).
**Reads:** section 4. **Given:** `trial-1.patch`, `trial-1-report.md`.
**Produces:** the engine as internal types of `Xahau`; `InternalsVisibleTo` for `Xahau.Engine.Tests`; in the props file the item groups `SharedEngineFile` and `XrplOnlyEngineFile`.

- [ ] **Step 1:** Shared are the files of `Xrpl/Amounts` but `DexSnapshotLoader.cs`, `Paths/*` and the partials of 1.2; and the three files of `Xrpl/Sugar`. Each begins with `#nullable disable`, and each public type in it has `#if XAHAU_ENGINE internal #else public #endif`. `Xahau.csproj` gets the constant and the `LangVersion` of `Xrpl`.
- [ ] **Step 2:** `Common.IssuedCurrency` is an internal twin with the full name of the one in `Xrpl`: its settable properties, `IsXrp` and `IsMpt`. `DexIds.Offer` calls `LedgerIds.Offer`; the other two throw `NotSupportedException`.
- [ ] **Step 3:** `LedgerRules.WhenNotGiven` throws `RulesNotGivenException`, internal, derived from `Exception` and from nothing else. `InvalidOperationException` would not do: the engine catches it, as the node does, and makes `tecINTERNAL` of it (`OfferCreateCrossing.cs:516`, `PaymentFlow.cs:520`, `RippleCalc.cs:101`, `AmmBookLiquidity.cs:144`).
- [ ] **Step 4:** `Xahau.xml` is packed without the members of `Xrpl.*`, which nobody can call. `check-packages.py` fails on one that is left.
- [ ] **Step 5:** Tests:

| Test | Asserts |
| --- | --- |
| `TestUEveryFileOfTheEngine_IsInOneOfTheTwoLists` | the files on disk under `Xrpl/Amounts` equal the union of both lists, without a common entry; the three files of `Xrpl/Sugar` are in the first |
| `TestUPublicTypes_AreTheRecordedOnes` | the exported types of `Xahau.dll` equal `PublicTypes.txt`; none is in a namespace that begins with `Xrpl.` |
| `TestUSharedFiles_KeepTheRules` | each has `#nullable disable`; every `#if` is `#if XAHAU_ENGINE`; none has `new LedgerRules()` or names `Xrpl.Client`, `Xahau`, or `Xrpl.Models` but `Xrpl.Models.Common.Common` |
| `TestURulesHaveToBeGiven` | with `null` for the rules `Run` of both, `XrplQuality.FromAmounts`, `XrplAmountMath.Add` and `Divide`, `OfferCrossing.MulRatio` throw `RulesNotGivenException`; and it comes through each of the four places that catch, called with a step that loses the rules |
| `TestUAnOfferCrosses` | 10 USD for 10 XAH against one offer: `tesSUCCESS`, nothing placed, both balances |
| `TestUIssuedCurrency_IsTheTwin` | the names and types of the settable properties of both sources are equal; `IsXrp` and `IsMpt` give the same for the four combinations of issuer and MPT id |

- [ ] **Step 6:** Commit `feat(xahau): the payment engine, compiled from the files of Xrpl`.

**Gate:** as 1.2, for both libraries; the public API of `Xahau` is unchanged; no new warnings; **packages**.

### Task 1.4: Versions, release checks, watched sources

**Owns:** `.ci-config/release-dry-run.sh`, `check-packages.py`, `check-watched-sources.sh`, `xahau-watched-sources.txt`; `.github/workflows/protocol-watch.yml`; versions in both `.csproj`; `CLAUDE.md`, `CHANGES.md`.
**Reads:** sections 4 and 11.

- [ ] **Step 1:** `Xrpl` gets the next minor version; `Xahau` too, unless 1.0.0 is not published yet. `check-packages.py` fails when a file of `SharedEngineFile` differs from the last release tag and the version of either package is already on nuget.org. The warning of `release-dry-run.sh`, which looks at the directory of a project, counts the linked files as well.
- [ ] **Step 2:** `check-watched-sources.sh` reads the shared files too, but only citations of the form `xahaud: View.cpp:302`: the others cite `rippled` and belong to `engine-watch`. Shown with a shared file that cites an unlisted one: red.
- [ ] **Step 3:** Add, each checked to exist at the pin: `src/xrpld/app/paths/Flow.cpp`, `RippleCalc.cpp`, `Credit.cpp`; `src/xrpld/app/paths/detail/XRPEndpointStep.cpp`, `StrandFlow.h`, `StepChecks.h`, `Steps.h`, `AmountSpec.h`, `FlatSets.h`; `src/xrpld/ledger/detail/View.cpp`, `ReadView.cpp`, `PaymentSandbox.cpp`, `ApplyStateTable.cpp`, `ApplyView.cpp`; `src/xrpld/ledger/View.h`; `src/xrpld/app/tx/detail/OfferStream.cpp`, `BookTip.cpp`, `Offer.h`; `src/xrpld/app/hook/detail/HookAPI.cpp`; `src/xrpld/app/misc/CanonicalTXSet.cpp`; `src/libxrpl/protocol/IOUAmount.cpp`, `Quality.cpp`, `Rules.cpp`; `src/libxrpl/basics/Number.cpp`; `include/xrpl/basics/Number.h`; `include/xrpl/protocol/XRPAmount.h`.
- [ ] **Step 4:** `follow_up` of `engine-watch` says that the files are shared and that a port is tested for both networks. `CLAUDE.md`: the shared engine, its rules, where new files are listed, the job `engine-compare` and its reference.
- [ ] **Step 5:** Commit `ci: shared engine files in releases and watches`.

**Gate:** **packages**; `check-watched-sources.sh`; `protocol-watch` started by hand with `dry_run`.

---

# Stage 2. Rules and arithmetic

### Task 2.1: Amendments and rules

**Owns:** `Xahau/Protocol/xahaud/features.macro`, `Xahau/Protocol/amendments.json`, `Tools/XahauProtocol/`, `.ci-config/xahau-release-watch.sh`; `Xahau/Engine/AmendmentClasses.cs`, `EngineRules.cs`; `Xahau/Quotes/XahauMarketAmendment.cs`, `XahauQuoteUnsupportedException.cs` with their lines in `PublicTypes.txt`; `Xrpl/Sugar/LedgerRules.cs`; `Tests/Xahau.Engine.Tests/TestUAmendmentClasses.cs`, `TestUEngineRules.cs`.
**Reads:** section 5. **Produces:**

```csharp
internal enum AmendmentClass { NoEffect, Rule, AssumedOn, Unsupported }
internal sealed record AmendmentEntry(string Name, string Id, AmendmentClass Class, bool Retired, bool Supported, string Reason);
internal static class AmendmentClasses
{
    internal static IReadOnlyList<AmendmentEntry> All { get; }                 // 127 at this pin
    internal static AmendmentEntry? Find(string id);
}
partial class LedgerRules   // shared, all false for the XRP Ledger
{
    internal bool AmountsBeforeNumber { get; init; }   // the arithmetic without fixUniversalNumber
    internal bool LockedBalances { get; init; }        // PaychanAndEscrowForTokens
    internal bool LayeredDebits { get; init; }         // debits of a line for each layer
    internal NumberRounding AmountRounding { get; }    // TowardsZero with AmountsBeforeNumber, else AmbientRounding
}
internal sealed record EngineRules(LedgerRules Rules, bool GenesisSequence, bool LedgerSequenceForNewAccounts, IReadOnlyList<string> Accepted)
{
    /// Throws XahauQuoteUnsupportedException with every amendment that stands in the way, not only the first.
    internal static EngineRules From(IReadOnlyCollection<string> enabledIds, IReadOnlyCollection<string> acceptedIds);
}
```

**How the table is made and kept.** `XahauProtocol table` reads the copy of `features.macro` and writes `amendments.json`: name, id (SHA-512Half of the name), `supported`, `retired`, and `askedIn`, the files below in which its C++ name (`featureX`, `fixY`) is a word, comments aside. The class and the reason are written by hand in `AmendmentClasses.cs`, because they are a judgement, and the places that were read stand in `Tests/Xahau.Engine.Tests/ReviewedAskedIn.txt`. When the pin moves, the pull request of the watch brings the new `amendments.json` and names the amendments whose `askedIn`, `supported` or `retired` changed, and the test is red until somebody has classified what is new and read the new places.

**What the release does not support.** An amendment with `Supported::no` can only be enabled by a later release, whose code nobody has read. Enabled, it is treated like an unknown one: refused unless accepted by id. `AMM` and `OwnerPaysFee` are refused always.

The files that are searched: `src/xrpld/app/paths/**`, `src/xrpld/ledger/**`, `src/xrpld/app/tx/detail/` with `Transactor.cpp`, `Payment.cpp`, `CreateOffer.cpp`, `OfferStream.cpp`, `Offer.h`, `apply.cpp`, `applySteps.cpp`, `InvariantCheck.cpp`, `Transactor.h`; `src/xrpld/app/hook/detail/applyHook.cpp` and `HookAPI.cpp`; `src/xrpld/app/ledger/Ledger.cpp`; `src/xrpld/app/misc/detail/TxQ.cpp`; `src/libxrpl/protocol/`.

The classes of what these sources ask in offers and payments. Whoever does the task reads each place again; a change of this table is a change of the plan.

| Class | Amendments, with the place |
| --- | --- |
| `Rule` | `fixUniversalNumber` (`Transactor.cpp:2233`): arithmetic. `PaychanAndEscrowForTokens` (`View.cpp:367`): locks. `fixReducedOffersV2` (`Offer.h:258`), `fixFillOrKill` (`StrandFlow.h:862`): the engine has them. `XahauGenesis`, `DeletableAccounts` (`ledger/View.h:1273-1284`): the first `Sequence` of a new account |
| `AssumedOn`: refuse when off | `Flow` (`RippleCalc.cpp:62`), `FlowCross` (`BookStep.cpp:741`, `CreateOffer.cpp:946`), `FlowSortStrands` (`StrandFlow.h:450`), `fix1515` (`BookStep.cpp:87`), `fix1781` (`XRPEndpointStep.cpp:364`), `fixQualityUpperBound` (`DirectStep.cpp:846`), `fixRmSmallIncreasedQOffers`, `fixReducedOffersV1` (`OfferStream.cpp:157,186`; `Offer.h:241`), `fix1578`, `ImmediateOfferKilled` (`CreateOffer.cpp:1208,1218`), `DepositAuth`, `DepositPreauth` (`Payment.cpp:392-396`), `fixSTAmountCanonicalize` (`Transactor.cpp:2232`), `TicketBatch` (`Transactor.cpp:770`), `Hooks` (`CreateOffer.cpp:172`: `OfferID`), `XRPFees`: the reserves in drops in `FeeSettings` |
| `AssumedOn`, retired: accepted when the entry does not list them | `TickSize`, `fix1373` |
| `Unsupported`: refuse when on | `AMM`; `OwnerPaysFee` (`RippleCalc.cpp:96`) |
| `NoEffect`, although asked there | `IOUIssuerWeakTSH`: only which hooks run afterwards, and we name the larger set. `NamedHooks`: such hooks count as listening. `BalanceRewards`, `IOURewardClaim`, `fix240819`: counters of the reward, no balance. `Touch`, `fixProvisionalDoubleThreading`, `fixCheckThreading`, `fixPreviousTxnID`: threading and metadata. `fixTakerDryOfferRemoval`: the crossing code from before `FlowCross`. `DeepFreeze`, `Clawback`, `ZeroB2M`, `InvariantsV1_1`, `fixIOULockedBalanceInvariant`, `fixNFTokenPageLinks`, `PWALoader`: checks after the engine or other transactions; the flags of a deep freeze are read without asking. `MPTokensV1`, `Credentials`, `PermissionedDomains`: only for fields that no class of the library has. `JsonTx`, `OnChainManifests`, `Import`, `RequireFullyCanonicalSig`, `fixMasterKeyAsRegularKey`: how a transaction is signed and numbered in forms that the wallet does not make. `RNG`, `Cron`, `ExtendedHookState`, `HooksUpdate1`, `fixXahauV3`, `fixHookAPI20251128`, `fix20260929`, `fix20261005`, `EscrowDestinationCancel`, `PriceOracle`, `XChainBridge`, `DID`: hooks and other types. `fixPageCap`: a directory of more than 262,144 pages. `AMMClawback`: nothing without `AMM`. `fixInnerObjTemplate`: only with `AMM`. `HookAPISerializedType240`, `fixHookMap`, `fixFloatDivide`: hooks. `fixCronStacking`: cron transactions. `NonFungibleTokensV1`, `NonFungibleTokensV1_1`, `fixNFTokenNegOffer`, `fixNFTokenDirV1`: other transactions. `fixIOULockedBalanceInvariant` and `DeepFreeze` have no effect only if no quote ends with what their checks refuse, which task 3.1 proves or refuses |
| `NoEffect`, not asked there | every other name of `features.macro`, with the reason "not asked in offers and payments" |

- [ ] **Step 1:** Tests of the table: names and ids of `All` equal those of `amendments.json`; every amendment of `source.json` is among them; `retired` agrees with `source.json`; an entry whose `askedIn` is not empty has a reason other than "not asked in offers and payments", and the other way round, but for those asked elsewhere or nowhere (`AMMClawback`, `PermissionedDomains`, `TickSize`, `XChainBridge`, `fix1373`); `askedIn` equals the reviewed list; no `Unsupported` is retired; what `source.json` calls enabled contains no `Unsupported`, and all of `AssumedOn` that is not retired is enabled, so that mainnet is not refused. `table --check` compares `features.macro` with the pinned commit.
- [ ] **Step 2:** `From` sets every `FixCleanup*`, `FixAMM*`, `MPTokensV2`, `LargeNumbers` and `LendingProtocolV1_1` to `false` and `LayeredDebits` to `true` always: the node keeps debits by layer whatever its arithmetic is.
- [ ] **Step 3:** Tests of the rules: the enabled amendments of `source.json` give `AmountsBeforeNumber`, `LockedBalances`, `FixReducedOffersV2`, `FixFillOrKill`; with `fixUniversalNumber` added `AmountsBeforeNumber` is off; without `PaychanAndEscrowForTokens` no locks; without `FlowCross` refused and named; without `TickSize` accepted; with `AMM` refused, and accepting its id does not help; with an unknown id refused, and accepted by its id in either case of letters; an amendment that the release does not support the same; with `AMM` and an unknown one both are named; an accepted id that is not enabled is not in `Accepted`.
- [ ] **Step 4:** Show that a new amendment is noticed: a copy of `features.macro` with one more line gives a red test that names it. Commit `feat(xahau): what each amendment means for a quote`.

**Gate:** **unit**, **compare**; `dotnet run --project Tools/XahauProtocol -- table --check`.

### Task 2.2: Vectors and the old arithmetic

**Owns:** `Xrpl/Amounts/XrplAmountMath.cs`, `XrplQuality.cs`, `OfferCrossing.cs`; `Tools/XahauArithmetic/`; `Tests/Xahau.Engine.Tests/TestUArithmetic.cs`, `Fixtures/arithmetic.txt.gz`, `Fixtures/placed.jsonl.gz`.
**Reads:** sections 3 and 10. **Given:** `trial-2-data/generator/`, `trial-2-data/placed.jsonl.gz`, the hunks of these three files in `trial-2-data/engine.patch`, the vector part of `trial-2-data/TestTrial.cs`.
**Produces:** no new names; the arithmetic follows `AmountsBeforeNumber` and `AmountRounding`.

- [ ] **Step 1:** The generator becomes the tool: `extract.py` cuts the functions out of the sources at the pinned commit unchanged, `run.sh` compiles them in a container pinned by digest and writes 2,000 rounds for each state of the switch. Operations: `mulRound`, `mulRoundStrict`, `divRound`, `divRoundStrict`, `divide`, `multiply`, `add`, `subtract`, `iouAdd`, `getRate`, `ceilIn`, `ceilInStrict`, `ceilOut`, `ceilOutStrict`, `composed`, `mulRatio`.
- [ ] **Step 2:** Added on purpose, not by chance: sums whose result is 9, 10 and 11 units, of both signs; operands 1, 15, 16 and 17 exponents apart; results at both ends of the range of mantissa and exponent; native results from fractions of 0.4, 0.5 and 0.6 drops. Left out and counted in the file: native times native with a product above 10^17 drops, which no offer or payment computes. No other line may be left out.
- [ ] **Step 3:** Write `TestUVectors`: every line gives the result in the file, `!error` for an exception. Expected: FAIL with the switch off, PASS with it on.
- [ ] **Step 4:** Implement. An amount is *built* by cutting; `Add` aligns the smaller exponent to the larger one by cutting before it adds, and a result of 10 units or less is zero (`xahaud: IOUAmount.cpp:130-172`); `Multiply` is the product divided by 10^14, plus 7, cut (`xahaud: STAmount.cpp:1205-1275`); `Divide`, `MulRatio` and `FromAmounts` build with `AmountRounding`; the strict division builds by cutting. The rounding of `Number` itself does not change.
- [ ] **Step 5:** `TestUPlacedOffers`: the quality of the 4,728 offers equals the last 16 digits of their `BookDirectory`, tick sizes included; at least 1,500 of them differ under `Number`, so that the test can fail.
- [ ] **Step 6:** Commit `feat(amounts): token arithmetic from before Number`.

**Gate:** both tests, **unit**, **compare**.

---

# Stage 3. What Xahau does differently

### Task 3.1: Debits by layer and locks

**Owns:** `Xrpl/Amounts/Dex/DexView.cs`, `DexSnapshot.cs`, `SnapshotRoll.cs`; `Tests/Xahau.Engine.Tests/TestULayeredDebits.cs`, `TestULocks.cs`, `TestUSnapshotCopies.cs`.
**Reads:** sections 3 and 5. **Given:** the hunks of these files in `trial-2-data/engine.patch`, which put the state elsewhere; `trial-2-data/results/layers-result.txt`.
**Produces,** both `null` in `Xrpl`:

```csharp
internal sealed class LayeredDebits;                                              // DexWorld.Debits: one for each evaluation, keyed by view and line
internal IReadOnlyDictionary<LineKey, XrplAmount> DexSnapshot.Locks { get; init; } // from the first account's side, with the sign of the balance
```

- [ ] **Step 1:** Debits as in `xahaud: PaymentSandbox.cpp:21-245`: for each view and line the debits of both sides and the balance before the first of them. `ApplyTo` adds them to those of the parent and keeps the parent's first balance; a view that is thrown away takes its own with it. `Spendable` goes from the view to its parents, adds the debits in that order, and takes the smallest of the amount now, the outermost first balance less the sum, and every first balance on the way. Without an entry there is no limit but the amount now.
- [ ] **Step 2:** Tests with amounts of 16 digits, worked out from the node's function and written with the steps: one, two and three layers; a sum whose order shows; a line credited and debited in turn; a layer thrown away; the issuer's side.
- [ ] **Step 3:** Locks as in `xahaud: View.cpp:302-402`: the lock is taken off the amount now, before the limit by debits; a result below zero or above the amount is zero. For the issuer, whose balance is negative, that gives zero, so a step from issuer to holder starts from zero (`xahaud: DirectStep.cpp:474-487`), while `check` sees the full balance (`:443-456`).
- [ ] **Step 4:** Tests from both ends and for a line stored with either account first: an owner with a lock smaller than, equal to and above what his offer gives; a sender; an issuer that pays a holder with a lock, with the limit reached and not reached; a holder with a lock in the middle of a path.
- [ ] **Step 5:** `TestUSnapshotCopies`: by reflection, every property of `DexSnapshot`, `DexTrustLine`, `DexAccount` and `DexOffer`, internal ones included, gets a value of its own; after `SnapshotAfter` and `WithoutOffer` every one that the transaction does not change is still there. A property that has no value in the test makes it fail. The second quote on a locked line sees the lock.
- [ ] **Step 6:** Commit `feat(amounts): debits by layer and locked balances`.

**From task 2.2.** Debits, first balances and locks are computed with `StepMath.Add` and `Subtract` with the rules, in the node's order: `balanceHook` adds the debits from the inner view outward and only then takes `lastBal - delta`; when layers are merged the value of the parent is the **left** operand. With cutting, the order shows. A remainder of up to 10 units is zero, also in "balance less lock" and in "first balance less debits": that is the node's behaviour and is not to be corrected. `DexView.Spendable` has one level today. `XrplAmountMath.ExactDifference` is never used for what the ledger computes.

**Gate:** **unit**, **compare** with memory and time.

### Task 3.2: Currency, orders, codes

**Owns:** `Xahau/Engine/EngineCurrency.cs`, `EngineOrders.cs`, `EngineCodes.cs`; `OfferCreateCrossing.cs`, `SnapshotRoll.cs` and `DexSnapshot.cs` after 3.1; `Tests/Xahau.Engine.Tests/TestUEngineCurrency.cs`, `TestUEngineOrders.cs`, `TestUOfferId.cs`, `TestUEngineCodes.cs`.
**Reads:** sections 3, 4 and 7. **Produces:**

```csharp
internal sealed class EngineCurrency   // one per quote; remembers how the caller spelled each code
{
    internal XrplAmount In(XahauAmount amount);            // XAH -> the marker "XRP" without issuer; a token -> 40 upper-case digits
    internal PathElement In(XahauPathStep step);           // an element XAH -> the marker
    internal IssuedCurrency In(XahauIssue issue);
    internal XahauAmount Out(XrplAmount amount);           // back, in the spelling of the transaction, else in that of the ledger
}
internal static class EngineOrders   // Fee missing: 0; number missing: the next one given here
{
    internal static OfferCreateCrossing.Order Of(OfferCreate offer, uint nextSequence, EngineCurrency currency);
    internal static PaymentFlow.PaymentOrder Of(Payment payment, uint nextSequence, EngineCurrency currency);
}
internal static string EngineCodes.Of(string code);
// Shared: Order.OfferId, Order.OfferIdIsForeign; uint? DexSnapshot.NewAccountSequence, null in Xrpl, which then does what it does today
```

- [ ] **Step 1:** Currency:

| Input | Expected |
| --- | --- |
| `XAH` 1,000,000 drops, there and back | equal |
| token `XRP`, in a book, as a line, in a path with and without issuer | an ordinary token; its book crosses; never native |
| `USD` and `0000000000000000000000005553440000000000` of one issuer in one offer | the same asset: `temREDUNDANT`, unless the wallet refuses it earlier |
| `USD` in the transaction and digits in the ledger, and the other way round | results in the spelling of the transaction |
| digits in lower case; `usd` and `USD` | the same asset; two assets |
| a code whose three letters are `xah` in any case | a `XahauAmount` of `XAH` with an issuer cannot be made; the other spellings give `temBAD_CURRENCY` for an offer and for a payment, found by the bytes as in `UintTypes.h:99-158` |
| a code of 160 bits that is no ISO code; a value of 16 digits at both ends of the exponent; a negative balance | equal after there and back |

- [ ] **Step 2:** Orders: every member of both records, set and not set, arrives; every flag; a step of a path with each allowed combination.
- [ ] **Step 3:** `OfferID` as in `CreateOffer.cpp:73-90,175-197,1024-1045`: an own offer is cancelled and frees its reserve before the crossing, like one named by `OfferSequence`; one that does not exist is no error; someone else's, and another object, give `tecNO_PERMISSION`; both fields give `temBAD_SEQUENCE`.
- [ ] **Step 4:** `EngineCodes`: `tecNO_DST_INSUF_XRP` is `tecNO_DST_INSUF_NATIVE`; the five `temBAD_SEND_XRP_*` are `temBAD_SEND_NATIVE_*`; `tecINTERNAL` throws `XahauQuoteUnsupportedException`, since it says that something could not be computed. A test takes every code that the shared files can return, by reading the sources, and asserts that the result is a code of `definitions.json`.
- [ ] **Step 5:** A new account: with `GenesisSequence` its `Sequence` is the close time of the parent, or 1 when that is 0; else with `LedgerSequenceForNewAccounts` the ledger; else 1 (`xahaud: ledger/View.h:1273-1284`).

**Left by task 3.1:**

- `tecINTERNAL` has three causes: a computation that failed, a line that would end below its lock, and a move of frozen funds. The reason goes into the exception (for a lock: "leaves less than is locked; sell slightly less"). It stays "unsupported" and is never reported as a definite `tecINVARIANT_FAILED`.
- `NewAccountSequence` is copied in both places of `SnapshotRoll` and gets a value in `TestUSnapshotCopies`.

- [ ] **Step 6:** Commit `feat(xahau): transactions of Xahau for the engine`.

**Gate:** **unit**, **compare**.

### Task 3.3: What a result rested on

A result is exact only if everything it rested on was known. One recorder says what was asked, from the first check to the last step. It is given in by the caller, so that it is also there when a transaction is refused.

**Owns:** every shared file under `Xrpl/Amounts/Dex/` after 3.2, in particular `DexView.cs`, `OfferCreateCrossing.cs`, `PaymentFlow.cs`, `BookCrossingStep.cs`, `StrandBuilder.cs`, `FlowSteps.cs`, `SnapshotRoll.cs`, `LedgerChanges.cs`; new `DexTrace.cs`; `Tests/Xahau.Engine.Tests/TestUTrace.cs`, `TestUBookBoundary.cs`, `TestUStrands.cs`.
**Reads:** sections 6, 7 and 8. **Produces,** in the shared files, all `null` in `Xrpl`:

```csharp
internal enum DexStage { Checks, Preclaim, Apply }
internal enum DexNeedKind { Account, Line, Book, EndOfBook }
internal sealed record DexNeed(DexNeedKind Kind, string First, string Second, string Currency, DexBook Book);
internal sealed class DexTrace                                   // one for each quote, made by the caller
{
    internal DexStage Stage { get; set; }
    internal bool RefusedInPreclaim { get; }                     // the code comes from preclaim, on the untouched state
    internal void Need(DexNeed need);
    internal void NativeRead(string account);                    // its XAH or owner count decided something, at Stage
    internal IReadOnlyCollection<DexNeed> Needs { get; }
    internal IReadOnlyCollection<(string Account, DexStage Stage)> NativeReads { get; }
}
// Run(snapshot, order, rules, DexTrace trace = null) for both
internal sealed class DexKnowledge                               // DexSnapshot.Knowledge; immutable
{
    internal bool IsAbsent(string account);
    internal bool IsAbsent(string account, string peer, string currency);
    internal bool HasBook(IssuedCurrency takerPays, IssuedCurrency takerGets);
    internal XrplQuality? Boundary(IssuedCurrency takerPays, IssuedCurrency takerGets);  // of a book loaded in part
}
internal sealed record FinalBalance(string Account, XrplAmount? Before, XrplAmount? After);  // on both results, only with a trace; null: no such line
internal sealed record TouchedCount(int Offers, int Accounts, int LinesChanged, int LinesMadeOrDeleted);  // the same
```

- [ ] **Step 1:** Every lookup of an account, a line or a book goes through one method that records a need when there is a `Knowledge` that does not prove absence. There is only one trace for preclaim, which makes a world of its own today (`OfferCreateCrossing.cs:186`), for the engine, and for results that are not applied, which have no world.
- [ ] **Step 2:** Reads of XAH and of the owner count that go past the view are recorded too: the balance before the fee for placing an offer (`OfferCreateCrossing.cs:354`), and those of a payment of XAH, of the sender and, for the exception of the deposit authorization, of the destination (`PaymentFlow.cs:529-541`). Taking the fee is no read; deciding whether it can be paid is one, at stage `Checks`, made by task 4.3.
- [ ] **Step 3:** `RefusedInPreclaim`: `tecUNFUNDED_OFFER` can come from preclaim (`:195`) and from the crossing, after the fee (`:460`), `tecNO_PERMISSION` from the `OfferID` in preclaim and from the deposit authorization in the engine. Each has a test that asserts the flag.
- [ ] **Step 4:** **The boundary of a book that was loaded in part.** It is the quality of the last offer that was loaded. It stays through every `After`, also when that offer is taken or cancelled. An offer placed since counts as loaded only when it is better than the boundary: one of the same quality stands behind those of its directory that were not read. A walk that comes to an offer behind the boundary records `EndOfBook`, as one that finds nothing does.
- [ ] **Step 5:** `SnapshotRoll` carries knowledge and boundary on. A line that a transaction deletes is proven absent afterwards.
- [ ] **Step 6:** Tests of the trace: a payment through three accounts whose middle line is unknown names that line; the same line proven absent gives the node's code and no need; an unknown issuer in preclaim; an unknown destination; an unknown book; `NativeReads` with their stage for a sender who sells XAH, one who sells a token and places the rest, one who sells a token with `ImmediateOrCancel`, a payment of XAH, and a poor destination.
- [ ] **Step 7:** Tests of the boundary, 50 offers of 100 loaded, two transactions: the first places an offer worse than the boundary, of the same quality, and better; it cancels the last loaded offer; the second takes 49, 50 and 51 offers. Needed or not needed in each of the twelve; with the whole book loaded never.
- [ ] **Step 8:** `TestUStrands`: the cases of `PayStrand_test` as a table, steps that are implied, loops, missing and frozen lines, `NoRipple`; and of `TheoreticalQuality_test` its property over 1,000 seeded strands: the upper bound of the quality is never worse than what the strand gives. They call functions in the node and send nothing, so nothing else covers them.

**Left by task 3.1:** `DexView.MovesFrozenFunds` takes an account that was not loaded as one without a global freeze: it records a need. A `tecINTERNAL` while needs are open is not final.

**Left by task 3.2:** the lookup of `OfferID` in preclaim records a need when the id is neither loaded nor proven absent.

- [ ] **Step 9:** In `Xrpl` nothing is recorded and nothing allocated. Commit `feat(amounts): what a result rested on`.

**Gate:** **unit**, **compare** with memory and time.

---

# Stage 4. Market and quotes

### Task 4.1: Public values

**Owns:** `Xahau/Quotes/`, every declaration of the section "Public API" but those of 6.1 and 2.1; `Xahau/Models/Common/XahauAmount.cs`; `PublicTypes.txt`; `Tests/Xahau.Tests/QuoteSamples.cs`, `TestUQuoteValues.cs`.
**Reads:** section 6.

- [ ] **Step 1:** Values, exceptions, options, `XahauAccepted`, `XahauQuality`, `RequireExact` and `RequireSuccess` are done here. The members that need the engine throw `NotImplementedException`; later tasks fill them and declare nothing. Programs 1 and 2 compile. If one needs a cast or does not compile, the API is changed here and in this plan.
- [ ] **Step 2:** `XahauAmount`: `<` and `<=` by value for mantissas and exponents apart, and for negative values; `USD` against its digits compares; another issuer, another currency, XAH against a token: `ArgumentException`; `null` on either side: `ArgumentNullException`, also for `null <= null`.
- [ ] **Step 3:** `XahauQuality`: the last 16 digits of a real `BookDirectory`; `IsBetterThan` for equal ones is `false` both ways; another pair, and the same pair the other way round, throw; two spellings of one currency are one pair.
- [ ] **Step 4:** Acceptance, on quotes made by hand: none; `HookCanRefuse` of the sender accepted for the sender; of sender and destination, accepted for the sender only: throws and names the destination; `RefusalBy` does not accept `HookCanChangeReserve` of the same account, and the other way round; `NotEnoughLoaded` and `StateNotExact` throw whatever is accepted; an account that has no reservation is no error; `tecKILLED` passes `RequireExact` and not `RequireSuccess`.
- [ ] **Step 5:** Options: a value outside its range throws when it is set; `MaxBookDepth` below `BookDepth` when it is used. Commit `feat(xahau): the types of a quote`.

**Gate:** **unit**.

### Task 4.2: The loader

**Owns:** `Xahau/Quotes/Loading/LedgerReader.cs`, `MarketLoader.cs`, `MarketState.cs`; in `XahauMarket.cs` `LoadAsync`, `Base`, `ForLedger`, `Rules`, `BalanceOf`; `Tests/Xahau.Engine.Tests/TestUMarketLoader.cs`, `ScriptedLedger.cs`; `Tests/Xahau.Tests/Integration/TestIMarketLoader.cs`.
**Reads:** sections 5 and 6. **Consumes** `EngineRules.From`, `EngineOrders.Of`, `DexKnowledge`, `DexTrace`. **Produces:**

```csharp
internal interface ILedgerReader                         // everything at one ledger hash
{
    XahauMarketLedger Ledger { get; }
    Task<T?> EntryAsync<T>(XahauLedgerEntrySelector selector, CancellationToken token) where T : XahauLedgerEntry;  // null: proven absent
    Task<BookPart> BookAsync(XahauIssue takerPays, XahauIssue takerGets, int depth, CancellationToken token);
}
internal sealed record BookPart(IReadOnlyList<LoadedOffer> Offers, bool IsWhole);
internal sealed record LoadedOffer(string Id, string Owner, XahauAmount TakerPays, XahauAmount TakerGets, string BookDirectory, uint? Expiration); // from a BookOffer or an OfferEntry
internal enum MarketNeedKind { Account, Line, Book, EndOfBook, Ticket, OfferToCancel, DepositPreauth, Hook, HookDefinition }
internal sealed record MarketNeed(MarketNeedKind Kind, string Key);
internal sealed class MarketState   // immutable: the snapshot of the engine, and what is outside it; each present, absent or unknown
{
    internal Loaded<T> Find<T>(MarketNeed need) where T : XahauLedgerEntry;    // IsKnown, Value
    internal JsonObject ToJson();                                              // for the stand test and the sample of the replay
}
internal static Task<MarketState> MarketLoader.LoadAsync(ILedgerReader reader, IReadOnlyList<XahauTransaction> transactions, XahauMarketOptions options, CancellationToken token);
internal static Task<MarketState> MarketLoader.DeepenAsync(ILedgerReader reader, MarketState state, IReadOnlyCollection<MarketNeed> needs, int depth, CancellationToken token);
```

How it loads:

1. The hash of the ledger, from `ledger`. An answer without `validated: true` ends the load. Every later request has this hash.
2. `Amendments` and `FeeSettings`. The rules are decided **here**, before a book is read. `FeeSettings` is read in either form, the fields in drops or `ReserveBase` and `ReserveIncrement`, as the node reads it (`Ledger.cpp:660-706`); without both reserves of one form the load fails. An `Amendments` that is absent enables nothing.
3. What the transaction names: sender, destination, issuers, the ticket, the offer to cancel by `OfferSequence` or `OfferID`, the entry of `DepositPreauth` when the destination asks for it, `Hook` and its definitions of sender and destination, the books of an offer and, for two tokens, both books to XAH.
4. The owners of the offers read: account and line of what the offer gives, line of what it asks for.
5. Then in rounds: run the engine on each transaction in turn; load what the trace needs; repeat until there is no need or a limit is reached, at most 20 rounds. The path of a payment is never worked out a second time in the loader.
6. `Hook` and definitions of every loaded account with `lsfTshCollect`.

- [ ] **Step 1:** Books: `book_offers` with `limit` = depth up to 100; the raw `TakerPays`, `TakerGets` and `BookDirectory`; the node's funded amounts are not read at all. Above 100 the pages of the directory as in `DexSnapshotLoader`: the rest of the last page, then the next directory by `ledger_data` from a marker. The order inside a page is the order of `Indexes`.
- [ ] **Step 2:** Tests with a scripted ledger that answers from a dictionary of entries and records the requests:

| Test | Asserts |
| --- | --- |
| absent account, line, offer, ticket, hook (`entryNotFound`; the answer names no ledger, the request that it repeats does, with its `index`) | proven absent |
| `lgrNotFound`, `tooBusy`, a lost connection, a time-out | the load ends with the client's exception; nothing counts as absent |
| `MaxRequests` used up just before the lookup of **each** `MarketNeedKind` | that object is unknown, not absent; the load ends without an exception |
| an answer with another `ledger_hash`, with none, for another index, not validated | `XahauMarketLoadException` |
| a market with `AMM` | refused before `book_offers` was sent |
| 100 offers with depth 100, and 101 | 100 never counts as whole without looking further; 101 are read in order; whole after the last page |
| a book with two directories, the first with three pages | the order of the ledger |
| a depth of 50 on a book of 60 | not whole; the boundary is the quality of the 50th; no request beyond |
| an offer that is not in the form of an offer, or of another book | `XahauMarketLoadException` |
| a payment through three accounts and two books | every line and book on it is loaded; the number of requests is recorded in the test |
| `MaxParallelRequests` = 2 | never three open |
| cancellation in round 2 | `OperationCanceledException`, nothing more is sent |
| `Ledger` = `Current`, `Closed`; other types than offers and payments; an empty list | `ArgumentException` |
| two spellings of one currency | each book is asked for once |

- [ ] **Step 3:** Stand test: `MarketState.ToJson` compared, field by field, with `ledger_entry` in binary form, for a line with a lock, qualities, both freezes and authorizations seen from the high and the low account.
- [ ] **Step 4:** Commit `feat(xahau): load a market`.

**Gate:** **unit**, **stand**.

**Left by task 3.1:**

- The key of `DexSnapshot.Locks` is `LineKey.Of`, whose first account is the first by the text of the address; the sign of `sfLockedBalance` follows the account ids. The loader turns the sign by the account id, and both orders are tested.
- A line whose lock could not be read is unknown.
- Both freeze flags of a line are loaded; one deep-freeze bit for both sides is enough.

**Left by task 3.2:**

- `Order.OfferIdIsForeign` is set only when the object that `OfferID` names is not an offer. An offer is loaded into the snapshot whoever owns it, so that the refusal of somebody else's offer ends when the offer is gone; its book does not count as loaded by it.
- The rules of the wallet run before `EngineOrders.Of`: an X-address of another network, contradicting tags, unknown flags and an empty `Paths` are refused there.
- `NewAccountSequence` is `EngineRules.NewAccountSequence` of the close time of `Base` and `Base.Index + 1`, given to the constructor of the snapshot.
- Every token code from the ledger goes into the engine as 40 upper-case digits.

**Left by task 3.3:**

- An offer that a transaction names (`OfferSequence`, `OfferID`) and that is not among the offers read from its book gets `EnteredLater = true`: of the price of the boundary, or worse, it stands behind offers that were not read.
- A book read in part always gets `WorstReadQuality`, the quality of the last offer read from the book, set explicitly. It is never left to be worked out from the listed offers.
- The snapshot always gets a `DexKnowledge` and its `ReadBooks`; with a recorder a snapshot without knowledge proves nothing.
- A line whose lock could not be read is not put into the snapshot, and the `DepositPreauth` of the destination is loaded by the loader: the engine asks for neither.

### Task 4.3: Quotes and `After`

**Owns:** `Xahau/Quotes/XahauQuote.cs`, `XahauOfferQuote.cs`, `XahauPaymentQuote.cs`, `XahauMarket.cs`, `Loading/TransactionChecks.cs`, `Loading/QuoteMapping.cs`; `Tests/Xahau.Engine.Tests/TestUOfferQuote.cs`, `TestUPaymentQuote.cs`, `TestUMarketAfter.cs`.
**Reads:** sections 6 and 7. **Produces:** the three `Quote`, `QualityOf`, `LargestTakerGets`, `NextSequence`, `Applied`, `After`, everything of a quote but reservations; and `internal static string? TransactionChecks.Refusal(XahauTransaction transaction, MarketState state, DexTrace trace, ICollection<MarketNeed> needs)`.

- [ ] **Step 1:** The order of the node (`xahaud: applySteps.cpp:141-176`, `Transactor.cpp:595-925`), after the rules of the wallet: account missing, `terNO_ACCOUNT`; number: `tefPAST_SEQ`, `terPRE_SEQ`; ticket: `terPRE_TICKET` when its number is not below the account's, `tefNO_TICKET` when it is proven absent, a need when it is unknown; `LastLedgerSequence` before `ForLedger`, `tefMAX_LEDGER`; a `Fee` above the balance, `terINSUF_FEE_B`, since it does not get past the open ledger; then the engine. The comparison of fee and balance is a native read at stage `Checks`, whatever it gives. `AccountTxnId` set: `XahauQuoteUnsupportedException`. Whether the `Fee` is high enough is not judged, and the documentation says so. `preflight` of the node comes before all of this and is what the rules of the wallet do; the engine is not run for a transaction that one of these checks refuses.
- [ ] **Step 2:** `Spent` and, for an offer, `Received` are what the final balances show: the difference over all lines of the sender in this asset, computed exactly and then cut to 16 digits, without `Fee`. For a payment `Received` is the delivered amount. Only for a payment to oneself in one asset, where the balance shows the difference of both, `Spent` is the engine's total. The same holds for an offer whose two assets have one code and one of which is the sender's own token. A payment pays with any of the sender's tokens of its code when it has no `SendMax` or one in the sender's own name, so there the sum is over all such lines, and "one asset" is one code; it is also one asset when `Amount` names the sender as issuer. **When an offer of the sender's own is taken in the transaction, `Spent` and, for an offer, `Received` are the engine's totals:** what the transaction as a whole paid and got, as if the offer were somebody else's. What the own offer gave and got is in `Offers`, the net is in `Accounts` and `Lines`, and `ForecastTotal` follows `Spent`. Without an own offer the totals and the balances differ by at most one unit of the sixteenth digit of the balance for each offer taken (300 seeded offers, 989 offers taken).
- [ ] **Step 3:** `ForecastTotal` = `Spent` + `Placed.TakerGets` times the transfer rate, rounded up; no rate for XAH and for the issuer as sender. `LargestTakerGets(total)`: XAH as it is; else `total` divided by the rate, rounded down, less one part in 10^12, which covers that every part that is taken rounds up. Test: 10,000 seeded cases, an offer with this `TakerGets` taken in 1 to 200 parts, by the issuer and by holders in turn: never more than `total`, and never less than `total` less three parts in 10^12, or one unit where that is larger, when every part pays the fee.
- [ ] **Step 4:** Mapping: final balances from the engine's view and never from differences; low and high account by the bytes of the account ids, not by the text of the addresses; every member that is `null` "unless `tesSUCCESS`"; `NotInDomain` cannot occur and throws; `IsApplied` is `false` for `tem`, `tef`, `ter` and `tel`.
- [ ] **Step 5:** **Too large.** The node answers `tecOVERSIZE` when a transaction changes more than 5,200 ledger objects (`xahaud: Protocol.h:54`, `Transactor.cpp`, `finishApply`), and pages of directories count, which a quote does not know. So an upper bound is computed from `TouchedCount`: 11 for each offer that is taken or removed (itself, and at most five pages in each of two directories, `xahaud: ApplyView.cpp`, `dirRemove`), 11 for each line that is made or deleted, 1 for each line changed and each account, and 20 for the transaction itself. Above 5,200 the quote throws `XahauQuoteUnsupportedException`. Tests at 5,199, 5,200 and 5,201, and for the second transaction of a plan. The limit of 1,000 removed offers after a `tecKILLED` lies behind this bound. The metadata are bounded too: above 918,744 bytes the node answers `tecOVERSIZE` as well (`ApplyStateTable.cpp:334-344`), and the bound on objects does not cover it, so the bytes have a bound of their own: 2,130 for each removed offer, 2,100 for each line made or deleted, 500 for each line changed, the JSON length of each account and 150, the remarks of offers and lines, 4,000 for each account that collects, and 12,000 for the transaction. The node counts, for a `tec`, what the run changed before it takes it back. Two cases have more of that than the engine's result shows, and only they are guarded, never for what `preclaim` refuses: `tecINSUF_RESERVE_OFFER` throws when the offers loaded would be above a bound if all were removed; a `tecPATH_PARTIAL` of a payment with `DeliverMin` is run once more without it, and a successful run gets the ordinary bounds.
- [ ] **Step 6:** Rows for offers: `tecKILLED` with and without an unfunded offer; `tecINSUF_RESERVE_OFFER`; a rest that is placed with the quality of the offer before the crossing; expiry at close time minus one, equal, and plus one, for the own offer and for one in the book; review focus 2, `LastLedgerSequence` = `Base.Index` and one more; review focus 4, an `ImmediateOrCancel` offer taken for a hundredth. `IsFilled` is `false` for a success with nothing placed in three cases, one row each: the funds ran out, the tick size rounded the rest to zero, the reserve for the rest was not there.
- [ ] **Step 7:** Rows for payments: XAH to an account; XAH that makes an account, `IsNew`, its number, and `tecNO_DST_INSUF_NATIVE` one drop below the reserve; `tecUNFUNDED_PAYMENT` one drop to each side of the edge, where the balance **before** the fee has to be at least the amount plus the larger of reserve and fee (`Payment.cpp:556-575`); `tecNO_DST`, `tecDST_TAG_NEEDED`; deposit authorization with, without and with the exception for a poor destination; a token through the issuer with a transfer fee; a book; `SendMax` one unit too small; `DeliverMin`; `tfLimitQuality`; `tfNoRippleDirect`; six paths of eight steps; the token `XRP` as a step; a payment to oneself, in one asset and in two; `tfPartialPayment` that delivers a hundredth.
- [ ] **Step 8:** `After`: the table of section 7, one row per line and for each: XAH, owner count, number, ticket, lines, offers. `tem`, `tef`, `ter`, `tel` give a state equal to the one before, without the transaction in `Applied`; an unknown result throws when `After` is read. The constructor of a quote with a known result requires the state after it, and the `NotImplementedException` of `After` goes: a forgotten state is a contradiction like the others. `RestsOn` of a quote is `Applied` of its market. `LargestTakerGets` throws `InvalidOperationException` when the issuer was not loaded. `Base`, `ForLedger`, `Rules` and the time stay. A placed offer can be crossed next, after those of the same quality. The old number gives `tefPAST_SEQ`, a ticket used twice `tefNO_TICKET`. A plan of ten equals the same ten on snapshots made by hand from the results.
- [ ] **Step 9:** 16 threads quote 100 different transactions on one market: every result equals the one computed alone. Commit `feat(xahau): quote offers and payments`.

**From task 2.2.**

- `FilledTakerPays` and `FilledTakerGets` of the engine are running sums in the arithmetic of the ledger, not the difference of the recorded amounts. `XahauQuotedOffer.Received` and `Paid` are the exact difference of the offer's amounts before and after, as the metadata shows them. A row for it: an offer of 100 of which `9999999999999999e-15` is taken, where the metadata give 9.9999999999999 and the filled sum is 9.999999999999999. `Xrpl` stays as it is.
- `Spent` of step 2 is a sum over lines: summed exactly, then cut once. `ExactDifference` rounds to nearest and is not the function for it.

**Left by task 3.2:**

- The result is named by `EngineCodes.Of(result)`: the code alone loses why it is `tecINTERNAL`.
- One `EngineCurrency` for each quote and thread, the transaction converted through it first; it is never kept in the market. Each quote makes an order of its own.
- `AccountTxnID`, `LastLedgerSequence`, a wrong number and a missing `Fee` are looked at here: `EngineOrders` does not.
- `tefEXCEPTION`, `tefINTERNAL` and `telFAILED_PROCESSING` are refused like `tecINTERNAL`.

**Gate:** **unit**.

**Left by task 4.2:**

- The constructor of `XahauMarket` takes the `MarketState` as an optional last argument; make it required.
- Set `Order.OfferIdIsForeign` from `MarketState.IsForeignOffer`.
- A `MarketState` builds its snapshot from the loaded entries. A state after a transaction holds the `SnapshotAfter` instead; `Find` and `Book` then still answer about the loaded ledger. `BalanceOf` reads the snapshot only.
- The rounds of the loader run the transactions in their order only: one of a plan, quoted alone on the market, may miss something.
- `ILedgerReader.BookAsync` takes the part of the book that is there. `DeepenAsync` has to be given the reader of the state, whose requests are counted on.

### Task 4.4: Hooks, reservations, `QuoteAsync`

**Owns:** `Xahau/Quotes/Loading/HookListeners.cs`, `Loading/Reservations.cs`, `XahauQuoting.cs`; the files of 4.3 for `Reservations`, `UncertainAccounts`, `LoadedPart`; `Tests/Xahau.Engine.Tests/TestUQuoteReservations.cs`, `TestUQuoteAsync.cs`, `TestUQuoteApi.cs`.
**Reads:** sections 6 and 8. **Produces:** `HookListeners.Listens(InstalledHook hook, HookDefinitionEntry? definition, HookDirection direction, XahauTransactionType type)`, `HookListeners.Collects(InstalledHook hook, HookDefinitionEntry? definition)`, both `internal static bool`.

- [ ] **Step 1:** `Listens` in the order of `applyHook.cpp:852-868`: the mask by direction on the hook, `HookOn` on the hook, the two of the definition, else all but `SetHook`. Eight rows, one for each first hit and both directions. An empty position does not listen. `HookName` is not looked at.
- [ ] **Step 2:** Which reservation, when. `Detail` names no account:

| Reservation | Rule |
| --- | --- |
| `NotEnoughLoaded` | anything that was asked for is unknown: a need of the trace, the ticket, the offer to cancel, the `DepositPreauth`, a hook or a definition of sender or destination, or the hooks of an account with `lsfTshCollect` whose line changed. Then `EngineResult`, amounts and lists are empty, `LoadedPart` is set, and no other reservation is given |
| `HookCanRefuse` | the hook of the sender (`Outgoing`) or of the destination of a payment (`Incoming`) listens, and neither `TransactionChecks` nor preclaim refused (`RefusedInPreclaim`): then no hook runs |
| `HookCanChangeReserve` | such an account is in `NativeReads` at stage `Apply`, that is, after its hook. Whether the amounts would change is not worked out |
| `StateNotExact` | the quote is on an `After`, and an account of its `NativeReads`, at **any** stage, was uncertain there; or an earlier quote of the plan had `HookCanRefuse`, `HookCanChangeReserve` or `StateNotExact`, accepted or not. Every quote compares fee and balance, so a further transaction of an uncertain account always has it |

- [ ] **Step 3:** `UncertainAccounts`: accounts with `lsfTshCollect` at either end of a line that the transaction makes or changes, and whose hook listens (`Incoming`) and collects, the sender not among them; and the accounts of `HookCanRefuse`, whose hooks can write state before the engine and once more after it. They stay uncertain for the rest of the plan. A line is changed also when only its flags change and when its balance ends as it began: the node goes by the objects it wrote and names both ends of each (`ApplyViewBase.cpp:283-296`). A deleted line gives nobody: the node compares with a view that no longer has it (`Transactor.cpp:2739-2742`, `ApplyViewBase.cpp:201-204`).
- [ ] **Step 4:** Rows: no hook; a hook of the sender that listens to `Payment`, for an offer; the same with a `HookOn` of zero; a destination; the issuer of a crossed token with a collecting hook: no reservation, but uncertain; the same without `lsfTshCollect`; an owner whose offer was only removed; `tecUNFUNDED_OFFER` from preclaim, without a reservation, and from the crossing, with one; `tecNO_PERMISSION` from both origins; a hooked sender who sells XAH, who places a token offer, and who sells a token with `ImmediateOrCancel`, which has `HookCanRefuse` alone; each unknown object of the first row of the table.
- [ ] **Step 5:** Review focus 1: the first quote accepted with `RefusalBy`, the second by another account about other tokens: `StateNotExact`, names the hook's account. And the fee: an account becomes uncertain in the first transaction; its second one, a token offer with `ImmediateOrCancel`, has `StateNotExact` with a balance on either side of the fee.
- [ ] **Step 6:** `QuoteAsync`: load; quote one after the other; while a quote has `NotEnoughLoaded`, load what it needs at the same hash, books at twice the depth, and begin again with the first. It ends without a need, at `MaxBookDepth` for each book that is needed, or at `MaxRequests`. `Fee` and number are checked before the first request. Tests: a book of 130 offers that a transaction takes 120 of: exact, every request with one hash; `MaxBookDepth` = 60; a plan whose second transaction needs more: the first is quoted again and equal; a plan that ends in an unknown quote is shorter; `lgrNotFound` after the first round: the client's exception, no quote; a missing `Fee`: nothing was sent.
- [ ] **Step 7:** `TestUQuoteApi`: every public member and overload is called once, `Quote(XahauTransaction)` for both types; no `NotImplementedException` is left in `Xahau/Quotes`.
- [ ] **Step 8:** The documentation of `XahauQuote` names the limit of what is looked at: a hook to which another account has given a grant (`HookGrants`) can write state of that account and so change its owner count (`HookAPI.cpp:2160-2215`). Whose grants exist is not loaded. Commit `feat(xahau): say when a quote is not exact`.

**Gate:** **unit**.

**Left by task 3.3:**

- A `tem` of the engine's preflight has no hook reservation either, as a refusal of `TransactionChecks` and of preclaim has none: no hook runs. A row for it in step 4. `RefusedInPreclaim` is `false` for such a result, so `IsApplied` and the code tell it.

**Left by task 4.2:**

- An unknown `DepositPreauth` is an empty list in the snapshot, and the engine answers `tecNO_PERMISSION` without a need. Ask `MarketState.Find` for the entry of destination and sender when the destination has `DepositAuth` or is itself unknown, and give `NotEnoughLoaded` when it is unknown.
- The same for the hooks and definitions of sender, destination and accounts with `lsfTshCollect`: ask `IsKnown`, and give `NotEnoughLoaded` when they are unknown.

**Left by task 4.3:**

- Done here, so that nothing unloaded comes out exact: `QuoteMapping.Unloaded` turns an unknown `DepositPreauth`, hook or definition (sender, destination, accounts with `lsfTshCollect` whose line changed) into `NotEnoughLoaded`. `Outcome.Missing` is the list `QuoteAsync` has to load; a quote does not keep it yet, nor the `DexTrace`, which has `NativeReads` and `RefusedInPreclaim` for the reservations.
- A quote of a hooked sender or destination has **no reservation** until this task: `HookCanRefuse` and `HookCanChangeReserve` are not there, and the documentation of `XahauQuote` says that hooks are not looked at. Take that sentence out.
- `LoadedPart` is null. `NotEnoughLoaded` is also given when the engine could not carry the transaction on and something was missing.
- A refusal of `TransactionChecks` runs no engine, so it has no needs, and `preflight` is what the rules of the wallet do.
- `tecINSUF_RESERVE_OFFER` over more than about 430 loaded offers throws `XahauQuoteUnsupportedException`, and so does a success or a missed `DeliverMin` above the bound on objects or on bytes (step 5 of 4.3). `QuoteAsync` that deepens books can come to it. The bytes of hook executions are an allowance, not a bound from the ledger.
- `Spent` and `Received` are the engine's totals where an offer of the sender's own is taken, where one line of the sender can carry both assets (the same code, one of the two the sender's own token), and for a payment to oneself with the code that pays (step 2 of 4.3). 4.5 and 5.1 compare these by the same rule.

**Left by task 4.4:**

- `UncertainAccounts` of a quote has those of all the steps before it, and collectors at either end of every made or changed line: it can name one that the node does not charge, as one that cannot pay its hook. 4.5 and 4.6 leave XAH and the owner count of these out of the comparison and do not require that they differ.
- The reservations are made for a known result only, in `Loading/Reservations.cs`; what a plan has in doubt is on the market (`XahauMarket.Doubt`), also on the one after a `tem` of the engine that hooks can turn into `tecHOOK_REJECTED`.
- `preflight` of the engine is out of reach through a quote: the rules of the wallet refuse all that it does.
- `XahauQuoting.PlanAsync` is the deepening loop. 6.1 needs the same for the alternatives on its one market.
- `QuoteAsync` throws `XahauQuoteUnsupportedException` for the whole plan when a step is above a bound of 4.3, step 5, and gives none of the steps before it. A plan loads for all its steps, so the guard of `tecINSUF_RESERVE_OFFER`, which counts the loaded offers, can refuse in a plan what it would not alone. The guide (6.2) says both.
- An account whose hook listens has `HookCanRefuse` on every quote and `StateNotExact` from the second of a plan. The replay (5.1, 5.2) counts both; on mainnet the limit of 5 % of step 2 of 5.2 may not hold for senders with hooks.

### Task 4.5: Stand: the comparison, amounts and rules

**Owns:** `Tests/Xahau.Tests/Integration/QuoteStand.cs`, `TestIQuoteOffers.cs`, `TestIQuotePayments.cs`, `TestIQuoteLines.cs`, `TestIQuoteLocks.cs`, `TestIQuoteFees.cs`, `TestIQuoteLarge.cs`; `Tests/Xahau.Tests/QuoteComparison.cs`, which task 5.1 compiles too; `.ci-config/xahau-expected-tests.txt`, `xahau-integration-shards.txt`, `check-xahau-tests.py`, `check-xahau-coverage.py`; `dotnet.test.yml`; `.github/workflows/xahau-stand-large.yml`.
**Reads:** sections 3, 7 and 10. **Given:** `trial-2-data/stand.py`, `trial-2-data/results/stand-result.txt`. **Produces:**

```csharp
internal sealed record QuoteScene(IReadOnlyList<(Party Sender, XahauTransaction Transaction)> Plan, Action<IReadOnlyList<XahauQuote>> Touches);
internal static Task<IReadOnlyList<XahauQuote>> QuoteStand.AppliedAsync(IXahauClient client, Func<Task<QuoteScene>> scene);      // equal to the ledger
internal static Task QuoteStand.NotAppliedAsync(IXahauClient client, Func<Task<QuoteScene>> scene, string code);                  // the last of the plan is refused
internal static Task QuoteStand.HookDivergesAsync(IXahauClient client, Func<Task<QuoteScene>> scene, Action<XahauQuote, XahauTransactionResponse> how);
internal static IReadOnlyList<string> QuoteComparison.Differences(XahauQuote quote, XahauTransactionResponse transaction);
```

- [ ] **Step 1:** `AppliedAsync` builds the scene **anew for each attempt**, at most five: a plan that landed too late may have changed what it is about. The transactions have `LastLedgerSequence` = `ForLedger`, so that one that is late is never applied. All are submitted before the ledger closes; an attempt counts when they are in `ForLedger` in their order with nothing between them that touches the scene. `Touches` asserts that the case is about what it says: so many offers taken, this one removed, a fee charged; a case without it does not compile.
- [ ] **Step 2:** `NotAppliedAsync`: the code of `submit` is the predicted one, and accounts, lines and offers of the scene are the same in the next validated ledger. `HookDivergesAsync` asserts how the ledger differs from the quote.
- [ ] **Step 3:** What is compared, for every applied transaction, both ways: a change that only one side has is a difference.

| Member | Compared with |
| --- | --- |
| `EngineResult`, `IsApplied` | the result in the metadata |
| `Accounts`, `Lines`, `Placed` with id and quality | the final and new fields of the nodes; before with the previous ones. For `UncertainAccounts` without XAH and owner count, and the test names whom it expects there |
| `Spent`, `Received` of an offer | the sender's balances in the metadata, by the rule of 4.3, step 2, worked out in the comparison itself; `Fee` taken off. Where an offer of the sender's own was taken the metadata give the net: add to it what the own offers got (to `Spent`) and what they gave (to `Received`), that is, `Spent` = net paid plus what the own offers got, `Received` = net got plus what they gave. The same for `Spent` of a payment |
| `Received` of a payment, `IsDeliveredInFull` | `delivered_amount` |
| `Offers`: what is left, `Paid`, `Received` | previous and final fields of the offer |
| `Offers`: the reason; `IsFilled`; `ForecastTotal` | not in the metadata: a fixed value in the case |
| `After` | loaded again at the validated ledger and compared as `MarketState`, for the last one of each plan |

  `QuoteComparison` has unit tests of its own: one changed digit in each row; a line and an offer that only the quote has, and that only the ledger has.
- [ ] **Step 4:** The groups. Amounts have 16 digits.

| Group | Cases |
| --- | --- |
| **A. Transfer fees** | 0.1 %, 0.25 % and 100 %, for an offer and for a payment; the issuer as sender, as owner of the offer and as destination; two issuers with different rates in one bridge; program 1 with a limit: the offer placed, then taken by a holder in three parts and by the issuer, never above the limit |
| **B. Locks** | a token escrow and a token channel; an owner, a sender and a holder in the middle of a path with a lock; the issuer pays a holder with a lock at and below the limit; a lock equal to the balance; released, and quoted again |
| **C. Rounding** | the plans of the trial: several offers in one crossing, one owner at three prices debited in several passes until nothing is left, sums whose digits are cut, offers of 1 drop and of 10 units; the stand has `fixUniversalNumber` off |
| **D. Offers** | tick size 5 and 15 for buying and selling; each flag and `Passive` with `Sell`; `FillOrKill` with and without `Sell`, one unit short; a bridge that is better than the direct book, worse, and mixed; self-crossing; an own offer named by `OfferSequence` and by `OfferID`, someone else's, one that does not exist; `Expiration` before and after the parent's close time; the token `XRP` in a book, against a token and as a step of a path; a token in digits |
| **E. Lines** (review focus 3) | global freeze of either token; a line frozen by the issuer and by the holder; deep freeze of the buyer and of an owner; `RequireAuth` with, without and with a line that is not there; `NoRipple` on both sides of an account in a path; `QualityIn` and `QualityOut` of 99 % and 101 %; a limit that is reached; a line that is made, and one that goes back to its defaults and is deleted; `tecNO_ISSUER` |
| **F. Payments** | deposit authorization, preauthorized, and the exception for a poor destination; a new account at the reserve; `DeliverMin` met and missed; `LimitQuality`; six paths; a payment to oneself through two books; a path that visits a book twice, `temBAD_PATH_LOOP`, not applied |
| **G. Large**, `TestCategory` `Large`, about 60 cases | the scenarios of `CrossingLimits_test` with books of 100, 200 and 350 offers, of many owners and of one, unfunded ones in front, a bridge with 150 on each side; those of `ReducedOffer_test`; a transaction above a bound of 4.3, step 5, throws. The bound on bytes is reached at about 270 offers of different owners and about 430 of one: such a case asserts the exception, and the node's result beside it |

- [ ] **Step 5:** **Time.** `integration-xahau` takes 13 to 17 minutes today, and the merge queue gives up after 30. It becomes two shards with a stand each, on the pattern of `integration-shard`: `xahau-integration-shards.txt` names the classes of the first, the second takes the rest. `check-xahau-tests.py` and `check-xahau-coverage.py` take several result files and run in a job of their own, which keeps the name `integration-xahau`. Limits: 5 minutes for a class, 18 for a shard; a class that is longer is split. Group G runs in `xahau-stand-large.yml`, started by hand, before each release and when the pin moves.
- [ ] **Step 6:** Commit `test(xahau): quotes against the stand`.

**Gate:** **stand** and the workflow for group G: every case equal, none with a reservation.

### Task 4.6: Stand: reserve, tickets, plans, hooks

**Owns:** `TestIQuoteReserve.cs`, `TestIQuotePlans.cs`, `TestIQuoteHooks.cs`, `TestIQuoteSamples.cs`; `Tests/Xahau.Tests/Fixtures/Hooks/count.wat`, `count.wasm`, the README there: `count` writes a new state entry for each transaction without needing a parameter, so that it also works after the engine.
**Reads:** sections 7 and 8. **Given:** as 4.5.

| Group | Cases |
| --- | --- |
| **H. Fee and reserve** | a sender of XAH who has exactly, one drop less and one drop more than fee, reserve and offer; the same for placing an offer, where the balance before the fee counts; a line that the crossing makes; a fee above the balance, not applied |
| **I. Tickets** | a used ticket frees a reserve that the crossing spends, that placing an offer needs, and does not help preclaim: `tecUNFUNDED_OFFER`; the id of an offer placed with a ticket; a ticket used twice, `tefNO_TICKET`, not applied |
| **J. Cancel** | a cancelled offer frees a reserve that the crossing spends, by `OfferSequence` and by `OfferID` |
| **K. A `tec`** | `tecKILLED` with an unfunded offer, an expired one and one to cancel; `tecPATH_PARTIAL` and `tecUNFUNDED_OFFER` with the same; each followed by a crossing in the same ledger that depends on what is left |
| **L. Plans** | two and three transactions of one sender; two senders on one book; the second takes what the first placed; program 2, also while one of the old offers was taken meanwhile |
| **M. Hooks of sender and destination** | `accept`: equal, `HookCanRefuse`; `reject`: the ledger has `tecHOOK_REJECTED` and the quote the reservation, for an offer, for the sender and for the destination of a payment; `state` that writes for a sender near the reserve: `HookCanChangeReserve`, and the ledger does differ; each form of the mask, with a hook that does not listen: equal, no reservation |
| **N. Hooks after the engine** | an issuer and an owner with `lsfTshCollect` and a collecting `count`: result and lines equal, the XAH of the account lower by its fee, its owner count higher, both named; without `lsfTshCollect`, without `hsfCOLLECT`: nothing differs and nobody is named; an owner whose only written line is deleted by the crossing: not charged and not named; a second quote that sells the XAH of this owner has `StateNotExact`; `foreign`, which writes into an account that gave a grant: the owner count differs and nobody is named, the limit of 4.4, step 8 |

**Order in a ledger (from 4.5).** In its first passes a closed ledger does not claim an ordinary `tec` but tries the transaction again after the others (`Transactor.cpp:2402-2423`, `BuildLedger.cpp:144-204`); `tecKILLED` is claimed at once. So in K and L a plan in which another `tec` is followed by a transaction of another sender cannot land in its order: such a case has one sender, and the crossing that depends on what the `tec` left is of the same account. A plan of two senders has only successes and `tecKILLED` before a change of sender. The same holds for tickets of one account, which do not wait for one another: they are in the order of their numbers. `QuoteStand` fails such a plan of several senders at once.

- [ ] **Step 1:** Write the groups. M and N use `HookDivergesAsync` where a difference is expected: otherwise the reservation would be proven by nothing.
- [ ] **Step 2:** `TestIQuoteSamples` runs programs 1 and 2 as they are compiled. Commit `test(xahau): quotes with tickets, plans and hooks`.

**Gate:** **stand**, both shards within their limit.

### Task 4.7: The proof is tested

**Owns:** `.ci-config/engine-mutations/*.patch`, `.ci-config/check-engine-mutations.sh`. Run by hand; no workflow.

- [ ] **Step 1:** One patch for each fault, applied alone. In the engine: `Add` without aligning; `Divide` to nearest; `MulRatio` rounded the other way; the transfer fee of the second book of a bridge left out; expiry with `>` instead of `>=`; locks lost in `SnapshotRoll`; the lock ignored for the issuer's side; one sum of debits instead of layers; the reserve of a used ticket counted late; `tecKILLED` that removes nothing; another `tec` that removes an unfunded offer; the boundary of a book forgotten in `After`. Around it: `Spent` without the transfer fee; `Paid` and `Received` of an owner swapped; two removal reasons swapped; `RefusedInPreclaim` never set; an unknown ticket taken for an absent one; an unknown hook taken for none; the fee check not recorded; `StateNotExact` never given; `tooBusy` taken for `entryNotFound`.
- [ ] **Step 2:** For each the script runs **unit** and, when that finds nothing, **stand**, and writes which test failed. A fault that none finds is a gap: the test is written here. Commit `test: faults that the proof has to find`.

**Gate:** all are found; the table with the finding tests is in the pull request.

---

# Stage 5. Mainnet

### Task 5.1: The replay tool

**Owns:** `Tools/XahauReplay/` (`Program.cs`, `Crawl.cs`, `Pick.cs`, `Replay.cs`, `AnswerStore.cs`, `Classes.cs`, `README.md`), `Tests/Xahau.Engine.Tests/TestUReplayTool.cs`; one line of `InternalsVisibleTo` in `Xahau.csproj`.
**Reads:** section 10. **Given:** `trial-2-data/` with `crawl.py`, `pick.py`, `replay.py`, `state.py`, `cases.jsonl.gz`, `left-out.json`.
**Consumes** `QuoteAsync` with `Ledger`, `ILedgerReader`, `QuoteComparison`. The state is loaded by the library and not by a script: the replay proves the loader too, and what it is compared with is the metadata alone.

```text
XahauReplay crawl <node> <store> [--from <ledger>] [--account <address>]...   history of trading accounts; from ledger 23,980,101 on
XahauReplay pick <store> <plan.json> [--hashes <file>]                        by class, with a fixed seed, for --keep cases, or exactly these
XahauReplay run <store> <plan.json> <report.md>                               loads, quotes, compares; can be stopped and goes on
XahauReplay quality <store> <count>                                           BookDirectory of placed offers
XahauReplay sample <store> <plan.json> <folder>                               answers of chosen cases for the unit tests
```

Unlike the scripts of the trial it starts from the issuers of the largest books at the start ledger; loads with `BookDepth` 20 and `MaxBookDepth` 400 and never takes a depth from the metadata; reads the amendments through the library; and keeps the answers in a folder of compressed JSON lines, one file for each ledger, so that nothing is asked twice.

- [ ] **Step 1:** Left out, by these reasons and no others, each with its number: emitted by a hook; an earlier transaction of the ledger touched an object of the market **or a directory of one of its books**, made an object that was proven absent, or placed an offer in one of its books, unless the transaction is the first of its ledger; its rules are refused (section 5); its fields have no class in the library, or the wallet refuses it; its account has 5 % of `keep`, the number of cases that the run is for, already, in the order of the plan. This is decided before the engine's result is looked at. One thing that an earlier transaction touches does not count: `FeeSettings`, when its node is a `ModifiedNode` whose `FinalFields` have `ReserveBaseDrops`, `ReserveIncrementDrops`, `ReserveBase` and `ReserveIncrement` as the object loaded from the parent has them, absent ones included, and whose `PreviousFields` name nothing but `AccountCount`. Xahau counts its accounts in that object, so every account that is made changes it, while a quote reads the reserves alone, and those of the ledger before hold for the whole ledger. The report gives the number of cases let in by this.
- [ ] **Step 2:** `run` first writes the prediction to the report file and only then reads the metadata. Failed transactions are replayed too, with their code.
- [ ] **Step 3:** Pace: at most five requests a second, one at a time, half as fast after each `slowDown` or `tooBusy`, stop after eight. The user agent is generic.
- [ ] **Step 4:** Tests: the rule for "touched before" with a line, a page of a book, a new offer, a new line, a first transaction; the same seed and store give the same plan; a changed digit, a line and an offer that only one side has are reported; the store never asks twice; a run that was stopped goes on without repeating. Commit `feat(tools): replay transactions of mainnet`.

**Gate:** **unit**; the 142 transactions of the trial by `--hashes`: of these, those that are not left out are equal, and the others are listed by reason. A run by `--hashes` has no gates for classes and shares.

### Task 5.2: The run and its sample

**Owns:** `Tools/XahauReplay/runs/`, `Tests/Xahau.Engine.Tests/Fixtures/Replay/*.gz`, `TestUReplaySample.cs`.

- [ ] **Step 1:** The plan is committed **before** the run: `keep` is 3,000 compared transactions, and the plan lists more, since some are left out. At least 100 each: several offers in one crossing; token against token; an unfunded offer removed; a payment through a book; a book of the token `XRP`; placed without crossing; failed with a `tec`, at least five codes. The first look at `pick` shows what cannot be reached; that is written down before the run, not after it. It takes some days at the pace of 5.1.
- [ ] **Step 2:** Run. **No difference is accepted among quotes without a reservation, and quotes with one, those without a result included, are at most 5 %.** The summary of the report says `met` or `NOT MET` for these, for no failed and no unquoted case, for the classes of step 1, for no account above 5 % of what was compared, for something compared, and for no case refused by the wallet, which stays `NOT MET` until a person has judged each such case. A difference stops the run: the cause is found, corrected with a unit test in a pull request of its own, and the whole plan runs again on the stored answers. A quote with a reservation is compared too, and its differences are listed apart.
- [ ] **Step 3:** 5,000 placed offers: the last 16 digits of `BookDirectory` equal `QualityOf`, tick sizes included.
- [ ] **Step 4:** The report has the counts by class, by code and by reason for leaving out; how often each reservation and each entry of `UncertainAccounts` stood; the depth needed; requests for each quote, median and highest, at depth 20 and, for 100 of them, at 50. If more than 5 % needed more than 50, the default of `BookDepth` is raised.
- [ ] **Step 5:** The sample: 60 cases, three or more of each class, the largest among them, at most 3 MB; the unit test feeds the recorded answers to the loader. Commit `test(xahau): replay of mainnet`.

**Gate:** the numbers of steps 1 to 3; the sample in **unit**.

**Left by task 5.1:**

- The tool links `Tests/Xahau.Tests/QuoteComparison.cs`: that file has to stay without other files of the tests. A quote whose sender has one line that carries both assets is compared only once the comparison handles it (task 4.5).
- `pick --keep 3000` lists 4,500 cases by default and chooses 170 of each class (`--margin 70`); a fifth to two fifths were left out. What it prints as `SHORT` or `ABOVE 5 %` is settled before the plan is committed.
- `crawl --pages 30` gave 2,004 candidates, of which 896 only placed, 4 token against token, 17 with the token `XRP` and two codes of `tec`. The classes of step 1 need many more pages.
- A change of the `AccountRoot` of a busy issuer earlier in a ledger leaves a case out as touched before.
- `run --depth 50` gives the requests of step 4; it needs a report of its own, and the store answers what it has. The summary gives the depth that the loader asked, which is what step 4 decides the default by.

### Task 5.3: Records of the node's own tests (optional)

Nothing depends on it, not even the release. It is worth doing when somebody has time: the transactions of `Flow_test`, `Offer_test`, `CrossingLimits_test` and `ReducedOffer_test` in both states of the arithmetic, among them the one with `fixUniversalNumber` on, which neither stand nor mainnet has today.

**Owns:** `Tools/XahauNodeRecords/`, `.github/workflows/xahau-node-records.yml` (by hand), `Tests/Xahau.Engine.Tests/TestUNodeRecords.cs`, `Fixtures/NodeRecords/`.

- [ ] A patch of `src/test/jtx` alone lets the test framework write each transaction with its result, the objects it changed, the ledger index, the parent's close time and the amendments, and at the beginning and the end of each case every object, so that the changes can be added up and checked. A variable leaves `fixUniversalNumber` out.
- [ ] The build runs on the free runners of GitHub with a cache between runs, at most three of six hours. Without a build the pull request keeps the patch and what stopped it.
- [ ] The engine runs each offer and payment; a difference is a fault of the engine until the sources show otherwise. Left out and counted by reason: cases that section 5 refuses, such as those without `FlowCross`, and codes of `tel`.

---

# Stage 6. For users

### Task 6.1: `QuotePathsAsync`

**Owns:** `Xahau/Quotes/XahauPathQuotes.cs`, `XahauQuoting.Paths.cs` (a partial of `XahauQuoting`), two lines of `PublicTypes.txt`; `Tests/Xahau.Engine.Tests/TestUQuotePaths.cs`, `Integration/TestIQuotePaths.cs`; program 3 in `QuoteSamples.cs`.
**Reads:** section 9.

- [ ] **Step 1:** The hash of the ledger first; `ripple_path_find` for this hash, with the asset of `SendMax`, or without one (XAH, or the sender's own token) of `Amount`, as its only `source_currencies` (the node takes `send_max` only with a destination amount of -1, `xahaud: PathRequest.cpp:328-335`); then one market for the payment without `Paths` and with each `PathsComputed`; then a quote for each. `Transaction` of each is the payment with these paths, all else unchanged. The amounts in the answer of the node are not used: it computes them differently. With `tfNoRippleDirect` the default path is not tried, and without an alternative `Quotes` is empty.
- [ ] **Step 2:** `ArgumentException`: `Paths` already set, since they would be thrown away; `SendMax` missing where `Amount` is a token and the sender is not its issuer. The ledger then takes at most the value of `Amount` in any of the sender's tokens of the code, one for one (`xahaud: Payment.cpp:49-64`): a limit of the number, not of the price. A `SendMax` in the sender's own name is allowed; when the full deliveries without a reservation do not all pay with the token of one issuer, read from the lines of the quotes, `BestFullDelivery` is `null`.
- [ ] **Step 3:** Tests: no alternatives, with and without `tfNoRippleDirect`; two alternatives that take the same offer, each quoted alone; one that fails; the same path twice is quoted once; the answer of another ledger throws; two partial deliveries, 90 for 100 and 1 for 1: both in `Quotes` in the order of the node, `BestFullDelivery` is `null`; the cheaper of two full ones, also when it comes second; one with a reservation is not chosen.
- [ ] **Step 4:** Stand: program 3 as it is, `Spent` and `Received` are those of the ledger. Another test compares the fee that the node asks for the payment without paths and with six; if they differ, the method asks for the fee of each alternative and this plan is changed.
- [ ] **Step 5:** Commit `feat(xahau): quote the paths that the node finds`.

**From task 2.2.** Outside a transaction the node uses the **new** arithmetic, whatever the ledger has enabled (`xahaud: IOUAmount.cpp:33-37`: the switch is on unless somebody sets it; only `apply`, `Transactor::operator()` and `TxQ` set it from the rules). So `LedgerRules.OutsideOfTransaction` has `AmountsBeforeNumber` off for path finding, while the quote of the payment itself keeps it on. A test shows both.

**Gate:** **unit**, **stand**.

**Left by task 6.1:**

- XAH for XAH is quoted without asking the node. With one source asset the node gives at most one way, so `Quotes` has at most the default path and that one. The node lists a set of paths only when the sender's funds deliver the whole `Amount` over it together with the default path (`xahaud: PathRequest.cpp:556-620`, `Pathfinder.cpp:419-441`): a partial payment can be left with the default path alone, and with `tfNoRippleDirect` a proposal can rely on the path that is forbidden and fall short.
- A way that cannot be quoted is in `Unquoted` and `BestFullDelivery` is taken from the rest. The guide (6.2) shows that a program looks at it, and that with a hook of sender or destination `BestFullDelivery` is always `null`.
- An answer of the node with an error ends the call, also the errors that only say that no path can pay, such as `actNotFound` for a token to an account that is not there. `QuoteAsync` gives the result code for such a payment. The guide shows this way out: `QuoteAsync` quotes the default path when the search fails, as on a node that does not search paths or is too busy.
- The guide says that a token needs a `SendMax`, and when `BestFullDelivery` is `null` for one in the sender's own name.
- `QuoteSamples.DeliverForTheLeastAsync` returns the `XahauPathQuotes`, which the stand test reads.
- "From task 2.2" above needs nothing: `Xahau` has no path finder of its own, and the quotes keep the arithmetic of a transaction.
- `MarketContext.AreAlternatives` makes the loader run each transaction on the loaded ledger; `XahauQuoting.DeeperAsync` is the step of deepening that plans and paths share.

**Left by task 3.1:**

- A path found by ranking is still quoted through `PaymentFlow`, which makes the checks after the engine.
- `Pathfinder.FreshView` makes every candidate on one `DexWorld`: each candidate gets debits of its own (`DexWorld.Debits`).

### Task 6.2: Guide and samples

**Owns:** `DocFx/Xahau-Quotes-Guide.md` and its translation `Xahau-Quotes-Guide.ru.md`, as the other guides have; `DocFx/toc.yml`; `README.md`, `Xahau/README.md`, `Examples/README.md`; `QuoteSamples.cs`, `TestUReadme.cs`, `Integration/TestIQuoteOpenOrder.cs`.
**Reads:** the whole specification.

- [ ] **Step 1:** The guide, in this order: what a quote is not (section 6); the three programs; what holds in the transaction itself: `Amount` with `SendMax` for a payment, price, flags and `LargestTakerGets` for an offer, and that `ForecastTotal` holds nothing; **one open order** (step 2); reservations, what accepting each costs, that `StateNotExact` cannot be accepted, so an account whose hook listens sends one transaction for each ledger; plans: `Submit` for each, then `WaitForOutcome`, each step can land alone, what to do when the second one was never sent; the order inside a ledger by number and then ticket, and that a `tec` can be tried again later in the same ledger; after **any** `tec` the offer that was to be cancelled is still there; load again for the next ledger; partial success; paths; amendments, `Majorities` and presets of a private node; grants of hooks; how many requests a quote costs, with the numbers of 5.2.
- [ ] **Step 2:** The sample `OneOpenOrder`: a loop over ledgers that has at most one order on its way. The record of the submission (`XahauSubmitOptions.RecordWith`) is stored before anything is sent; as long as there is one, the loop asks `WaitForOutcome` and neither quotes nor fills in anything; only a final outcome, applied, failed or expired, removes the record; what was bought is taken off what is still wanted. It starts with a stored record after a restart too.
- [ ] **Step 3:** `TestIQuoteOpenOrder`: the sample sends through a function that it is given, and that of the test holds the signed order back for four ledgers before the node gets it. The loop has made one order, not five. And the same with the process stopped in between, and with an order that expires.
- [ ] **Step 4:** Every C# block of the guide is a method of `QuoteSamples.cs`; the test compares the texts. A reader who has not worked on this writes program 2 from the guide alone; what he asks goes into the guide. The example bot does not trade; its README links the guide.
- [ ] **Step 5:** Commit `docs(xahau): quotes`.

**Gate:** **unit**, **stand**, DocFx without warnings.

### Task 6.3: Closing

- [ ] **Step 1:** `CHANGES.md`: `Xahau`: the namespace and its types, the operators of `XahauAmount`; `Xrpl`: that the engine files are shared and nothing changed. `CLAUDE.md`: `Xahau.Quotes`, the tools, how to classify an amendment, and what to do when the pin moves: vectors, table, group G, sample. `.ci-config/xahau-release-watch.sh` lists these four in its pull request.
- [ ] **Step 2:** Section 10 of the specification, sentence by sentence, with the link to its evidence, in the pull request.
- [ ] **Step 3:** The branch leaves the triggers of task 1.1; `engine-compare` and the two shards stay. **packages**, with an application that references both libraries and uses `Xrpl.Amounts` and `Xahau.Quotes` in one file.
- [ ] **Step 4:** A review of the whole branch by a reader who has not worked on it. Then one pull request into `dev`, after the support of Xahau itself. The owner decides on the merge.

---

# Decisions

Those that change the contract are in the specification, with their reasons. These are left to the plan:

| # | Decision | Reason |
| --- | --- | --- |
| 1 | The loader runs the engine to learn what is needed | a second version of the rules for paths would drift; the engine cannot ask for less than it reads |
| 2 | An error of the node ends the load with an exception; only the limits of the caller leave something unknown | a program can repeat a load; a quote with half a market helps nobody |
| 3 | `XahauQuoteNotSuccessfulException` beside `XahauQuoteNotExactException` | "the ledger will refuse this" and "I do not know" need different answers from a program |
| 4 | A `Fee` above the balance is `terINSUF_FEE_B`; `AccountTxnId` is not supported | it does not get past the open ledger; in a plan it needs the hash of a transaction that is not signed yet |
| 5 | `Spent` is what the balances show, not the sum of the engine | the ledger rounds in every pass; only this can be compared with it |
| 6 | `XahauGenesis` and `DeletableAccounts` are followed, not assumed | they only give the first number of a new account |
| 7 | The replay uses the library's own loader | the loader is part of what a user relies on; the metadata stays an independent witness |
| 8 | **Later, in `Xrpl.Amounts`:** debits by layer, and the boundary of a book loaded in part | both change published results in rare cases, so they are corrections of their own with a release note, not part of this feature |
