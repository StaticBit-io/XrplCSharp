# Prices and payments for Xahau: implementation plan

**Goal:** A bot or a wallet on Xahau learns from one snapshot of the ledger what an offer or a payment will do, to the last digit, or learns that this cannot be said.

**Architecture:** The engine of `Xrpl/Amounts` is compiled into `Xahau` too, from the same files, as internal types. What differs between the networks is a rule at run time or a seam with one implementation per library. `Xahau.Quotes` is a public layer of its own on top: loader, quotes, reservations.

**Tech stack:** .NET 10/11, MSTest, Docker, GitHub Actions; C++ and Python only for vectors and records of the node.

**Specification:** `specs/2026-12-26-xahau-quoting-design.md`, revision 4. "Section 6" below means a section of it. It decides wherever this plan is silent.

**Before the start:** the correction of `Xrpl.Amounts` for the reserve of a used ticket and a cancelled offer is merged by its own pull request and is in `feat/xahau-quoting`. No task repeats it.

## Constraints for every task

- Branch from `feat/xahau-quoting`, one pull request per task into it, conventional commits in English, an independent review before the merge.
- **Nothing changes for `Xrpl`:** no public name, no result, no dependency, behaviour without rules included. At most 1,024 bytes more allocated per call, whatever the size of the book. No test of `Tests/Xrpl.Tests` is changed to make it pass.
- `Xrpl` and `Xahau` never reference each other. No `InternalsVisibleTo` between them.
- Shared files: no type of a client or a model but `Common.IssuedCurrency`; `#nullable disable`; the only `#if` is `XAHAU_ENGINE`, and only for the visibility of a type. New members for Xahau are `internal`.
- New behaviour of the engine stands behind a rule that is off for the XRP Ledger, or behind a value that is `null` there.
- Node: `xahaud` `2026.12.7-release+4453`, commit `22678ca`. The engine is ported from `rippled` 3.5.0. Rules come from the sources at these places, not from memory; cite file and line in the code. A cited file has to be in `.ci-config/xahau-watched-sources.txt`.
- Public API: exactly the signatures in "Public API" below. A task that needs another one changes this plan in the same pull request.
- A quote that is wrong is worse than none. Where a task finds a case that it cannot decide, the quote gets a reservation or throws.
- Tests that need the engine's internals are in `Tests/Xahau.Engine.Tests`, which references `Xahau` alone. Tests of the public API and of the stand are in `Tests/Xahau.Tests`, which references both libraries and so must not name a shared type: it would be ambiguous. Classes begin with `TestU` or `TestI`. MSTest `Assert` only.
- Explicit types instead of `var`; comments in English that say why.
- A new stand test raises the number in `.ci-config/xahau-expected-tests.txt`.

The commands used as gates:

| Name | Command |
| --- | --- |
| **unit** | `dotnet test --settings test.runsettings --filter "TestU"` |
| **stand** | `docker compose -f .ci-config/docker-compose.xahau.yml up -d --build`, then `dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI"` |
| **compare** | `bash .ci-config/compare-engines.sh` (task 1.1) |
| **packages** | `bash .ci-config/release-dry-run.sh` and the CI job `compatibility` |

## Review focus

Five ways in which a user can be hurt that no test of the specification covers. Each has a test in the task named.

1. **A plan whose first transaction a hook can refuse.** The user accepts `HookCanRefuse` for the first quote. The second then rests on something that may not happen, so it must say `StateNotExact`, whatever it read. Task 4.6.
2. **A market that is minutes old.** A program loads once and quotes in a loop. Each quote names the ledger it is about in `ForLedger`, and a transaction whose `LastLedgerSequence` is before that ledger gives `tefMAX_LEDGER`. Task 4.3.
3. **An issuer that froze the token or did not authorize the holder.** Global freeze, freeze of a line from each side, deep freeze, `RequireAuth`, `NoRipple` between two peers: code and amounts are those of the ledger. Task 4.8, group E.
4. **A partial success.** A payment with `tfPartialPayment` that delivers a hundredth, and an `ImmediateOrCancel` offer that is taken for a hundredth, are `tesSUCCESS` and pass `RequireSuccess`. `IsDeliveredInFull` and `IsFilled` are `false`, and the documentation of `RequireSuccess` says that it does not ask for them. Tasks 4.3, 4.4.
5. **One currency in two spellings.** `USD` in one amount and its 40 digits in another, inside one transaction or across a plan, are one asset: a book is loaded once, the offer `USD` against `USD` in digits of the same issuer is refused, and results come back in the spelling of the transaction. Task 3.1.

## Files

| Path | What it holds | Task |
| --- | --- | --- |
| `Tools/EngineCompare/` | runs one build of the engine over generated inputs and writes what came out | 1.1 |
| `.ci-config/compare-engines.sh`, `engine-expected-differences.txt` | builds both sides, compares, checks allocations | 1.1 |
| `Xrpl/Amounts/Dex/*.Models.cs`, `Xrpl/Amounts/XrplAmount.Currency.cs`, `Xrpl/Sugar/LedgerRules.Node.cs`, `Xrpl/Amounts/Dex/DexIds.cs` | what of the engine only `Xrpl` compiles | 1.2 |
| `Xrpl.Engine.Shared.props` | the list of shared files and of those of `Xrpl` alone | 1.3 |
| `Xahau/Engine/` | `Common.cs`, `EngineSeams.cs`, `EngineCurrency.cs`, `AmendmentClasses.cs`, `EngineRules.cs` | 1.3, 2.1, 2.2, 3.1 |
| `Xahau/Quotes/` | the public types, one file each; `XahauQuoting.cs` with the extension methods | 4.1 to 4.7, 6.1 |
| `Xahau/Quotes/Loading/` | internal: `LedgerReader.cs`, `MarketLoader.cs`, `MarketState.cs`, `TransactionChecks.cs`, `HookListeners.cs` | 4.2 to 4.6 |
| `Xahau/Protocol/amendments.json`, `Xahau/Protocol/xahaud/features.macro` | every amendment of the pinned release and the files that ask it | 2.1 |
| `Tests/Xahau.Engine.Tests/` | unit tests of the shared engine under the rules of Xahau, vectors, records of the node, sample of the replay | 1.3 on |
| `Tests/Xahau.Tests/Integration/QuoteStand.cs`, `TestIQuote*.cs` | predict, submit, compare | 4.8, 4.9 |
| `Tools/XahauArithmetic/`, `Tools/XahauNodeRecords/`, `Tools/XahauReplay/` | vectors; patch and workflow for the node's own tests; replay of mainnet | 2.3, 2.5, 5.1 |

## Tasks and order

| Stage | Task | Waits for | Beside |
| --- | --- | --- | --- |
| 1 | 1.1 Compare engines | | 2.1, 2.5 |
| | 1.2 Split inside `Xrpl` | 1.1 | 2.1, 2.5 |
| | 1.3 Links and test project | 1.2 | 2.1, 2.5 |
| | 1.4 Versions, release checks, watched sources | 1.3 | 2.2 |
| 2 | 2.1 Table of amendments | | 1.1 to 1.3 |
| | 2.2 Rules | 1.3, 2.1 | 1.4 |
| | 2.3 Vectors and the old arithmetic | 2.2 | 2.4, 3.1 |
| | 2.4 Debits for each layer | 2.2 | 2.3, 3.1 |
| | 2.5 Records from the node's own tests | | everything up to 3.5 |
| 3 | 3.1 Currency | 2.2 | 2.3, 2.4 |
| | 3.2 Locks | 2.4 | 3.3 |
| | 3.3 `OfferID`, names of codes, new accounts | 3.1 | 3.2 |
| | 3.4 What the engine asked for | 3.2 | |
| | 3.5 The records replayed | 2.5, 3.3, 3.4 | stage 4 |
| 4 | 4.1 Public values | 1.3 | stage 3 |
| | 4.2 Loader | 3.4, 4.1 | |
| | 4.3 Offer quotes | 4.2 | |
| | 4.4 Payment quotes | 4.3 | 4.5 |
| | 4.5 `After` and plans | 4.3 | 4.4 |
| | 4.6 Hooks and reservations | 4.4, 4.5 | |
| | 4.7 `QuoteAsync` | 4.6 | 4.8 |
| | 4.8 Stand: amounts and rules | 4.4 | 4.6, 4.7 |
| | 4.9 Stand: tickets, plans, hooks | 4.7, 4.8 | 5.1 |
| | 4.10 The proof is tested | 3.5, 4.9 | 5.1 |
| 5 | 5.1 Replay tool | 4.7 | 4.9, 4.10 |
| | 5.2 The run and its sample | 5.1, 4.9 | 6.1 |
| 6 | 6.1 `QuotePathsAsync` | 4.7 | 5.2 |
| | 6.2 Guide and bot | 6.1 | |
| | 6.3 Closing | all | |

Nothing waits for 2.5 but 3.5, and 3.5 has a fallback.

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
    /// The transactions quoted since Base, in their order. Not empty: this state is in no ledger.
    public IReadOnlyList<XahauTransaction> Applied { get; }
    /// The next Sequence of a loaded account, counting Applied. ArgumentException for an account that was not loaded.
    public uint NextSequence(string account);
    /// What the account holds, locked amounts included; zero without a line; null when it was not loaded.
    public XahauAmount? BalanceOf(string account, XahauIssue asset);
    /// The price at which the ledger would order this offer, tick size included.
    public XahauQuality QualityOf(OfferCreate offer);

    public XahauOfferQuote Quote(OfferCreate offer);
    public XahauPaymentQuote Quote(Payment payment);
    public XahauQuote Quote(XahauTransaction transaction);
}

public sealed record XahauMarketLedger(uint Index, string Hash, DateTimeOffset CloseTime);

public sealed record XahauMarketOptions
{
    /// The validated ledger to load; null for the last one. A name other than "validated" is an ArgumentException.
    public XahauLedgerSpecifier? Ledger { get; init; }
    /// Offers read of each book, 1 to 1,000.
    public int BookDepth { get; init; } = 50;
    /// How deep QuoteAsync may go when the first depth was not enough, BookDepth to 1,000.
    public int MaxBookDepth { get; init; } = 400;
    /// Requests at the same time, 1 to 16.
    public int MaxParallelRequests { get; init; } = 4;
    /// Requests in all, 1 and up. What is missing when they are used up is unknown.
    public int MaxRequests { get; init; } = 5_000;
    /// Ids of amendments that the library does not know and that the caller takes responsibility for.
    public IReadOnlyCollection<string> AcceptedAmendments { get; init; } = [];
}

/// The amendments of a market.
public sealed class XahauMarketRules
{
    public IReadOnlyList<XahauMarketAmendment> Enabled { get; }
    /// Those that have a majority and will be enabled if they keep it.
    public IReadOnlyList<XahauMarketAmendment> Majorities { get; }
}

/// Name is null and IsSupported false for one the library does not know. MajoritySince is set in Majorities only.
public sealed record XahauMarketAmendment(string Id, string? Name, bool IsSupported, DateTimeOffset? MajoritySince);

/// What a transaction would do in ForLedger.
public abstract class XahauQuote
{
    /// The transaction that was quoted: send exactly this one.
    public abstract XahauTransaction Transaction { get; }
    public uint ForLedger { get; }
    /// The code of the node; null when not enough was loaded.
    public string? EngineResult { get; }
    /// Whether a ledger takes it (tes, tec) and charges the fee; null when EngineResult is.
    public bool? IsApplied { get; }
    /// All that the sender pays, transfer fees included, without Fee; null unless the result is tesSUCCESS.
    public XahauAmount? Spent { get; }
    /// What the sender of an offer, or the destination of a payment, receives; null unless tesSUCCESS.
    public XahauAmount? Received { get; }
    /// Offers that were taken, changed or removed, in the order of the ledger object id.
    public IReadOnlyList<XahauQuotedOffer> Offers { get; }
    /// Accounts whose XAH, owner count or number changes, with the final values.
    public IReadOnlyList<XahauQuotedAccount> Accounts { get; }
    /// Lines that change, are made or deleted, with the final balances.
    public IReadOnlyList<XahauQuotedLine> Lines { get; }

    /// Every reason why the ledger may differ; empty when there is none.
    public IReadOnlyList<XahauReservation> Reservations { get; }
    /// Accounts whose XAH and owner count can end differently because of hooks. No reservation.
    public IReadOnlyList<string> UncertainAccounts { get; }
    /// Amendments that were accepted by id and are enabled. No reservation.
    public IReadOnlyList<string> AcceptedAmendments { get; }
    /// What the loaded part gives, only with NotEnoughLoaded: to show to a person, never to act on.
    public XahauLoadedPart? LoadedPart { get; }

    /// This quote, or XahauQuoteNotExactException when it has a reservation that is not accepted here.
    public abstract XahauQuote RequireExact(params XahauReservationKind[] accept);
    /// RequireExact, and XahauQuoteNotSuccessfulException when the result is not tesSUCCESS.
    /// A partial success passes: see IsFilled and IsDeliveredInFull.
    public abstract XahauQuote RequireSuccess(params XahauReservationKind[] accept);

    /// The market for the next transaction of the same ledger. InvalidOperationException when the result is not known.
    public XahauMarket After { get; }
}

public sealed class XahauOfferQuote : XahauQuote
{
    public override OfferCreate Transaction { get; }
    /// Spent, and what the placed rest costs when it is taken whole, at the transfer rate of this ledger. Without Fee.
    public XahauAmount? MostSpent { get; }
    /// The rest in the book; null when nothing is placed.
    public XahauPlacedOffer? Placed { get; }
    /// Whether nothing was left of the offer; null unless tesSUCCESS.
    public bool? IsFilled { get; }
    public override XahauOfferQuote RequireExact(params XahauReservationKind[] accept);
    public override XahauOfferQuote RequireSuccess(params XahauReservationKind[] accept);
}

public sealed class XahauPaymentQuote : XahauQuote
{
    public override Payment Transaction { get; }
    /// Whether Amount arrives whole; false for a partial payment that delivers less; null unless tesSUCCESS.
    public bool? IsDeliveredInFull { get; }
    public override XahauPaymentQuote RequireExact(params XahauReservationKind[] accept);
    public override XahauPaymentQuote RequireSuccess(params XahauReservationKind[] accept);
}

public enum XahauReservationKind { NotEnoughLoaded, HookCanRefuse, HookCanChangeReserve, StateNotExact }

/// Accounts: whose hook, or whose state. Detail: a sentence for a log.
public sealed record XahauReservation(XahauReservationKind Kind, IReadOnlyList<string> Accounts, string Detail);

public sealed record XahauLoadedPart(string EngineResult, XahauAmount? Spent, XahauAmount? Received);

public enum XahauOfferChange { Taken, TakenInPart, Unfunded, Expired, Empty, DeepFrozen, TooSmall, Unauthorized, SelfCrossed, Cancelled }

/// TakerPays and TakerGets are what is left, null when the offer is gone; Paid and Received are the owner's part.
public sealed record XahauQuotedOffer(string OfferId, string Owner, XahauOfferChange Change,
    XahauAmount? TakerPays, XahauAmount? TakerGets, XahauAmount Received, XahauAmount Paid);

public sealed record XahauPlacedOffer(string OfferId, XahauAmount TakerPays, XahauAmount TakerGets, XahauQuality Quality);

public sealed record XahauQuotedAccount(string Account, bool IsNew, XahauAmount BalanceBefore, XahauAmount Balance,
    uint OwnerCount, uint Sequence);

/// From the side of Account, which is the low account of the ledger object. Balance is null when the line is deleted,
/// BalanceBefore when it is new.
public sealed record XahauQuotedLine(string Account, string Peer, string Currency, XahauAmount? BalanceBefore, XahauAmount? Balance);

/// The price of an offer as the ledger orders it. A smaller Value is better for who takes the offer.
public readonly record struct XahauQuality(ulong Value)
{
    /// From the last 16 digits of a BookDirectory.
    public static XahauQuality FromBookDirectory(string bookDirectory);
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
    public static Task<IReadOnlyList<XahauQuote>> QuoteAsync(this IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
    /// Asks the node for paths and quotes each answer, and the default path, on one market.
    public static Task<XahauPathQuotes> QuotePathsAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default);
}

/// Alternatives share the same offers: they cannot be added up.
public sealed class XahauPathQuotes
{
    public XahauMarket Market { get; }
    /// Every alternative: exact successes first, the cheapest of them at the top, then the rest.
    public IReadOnlyList<XahauPaymentQuote> Quotes { get; }
    /// The cheapest that is exact and tesSUCCESS; null when there is none.
    public XahauPaymentQuote? Best { get; }
}
```

Exceptions, all derived from `XrplException`:

| Type | Members | Thrown by |
| --- | --- | --- |
| `XahauQuoteUnsupportedException` | `IReadOnlyList<XahauMarketAmendment> Amendments`, empty for a transaction | `LoadAsync` for amendments (section 5); `Quote` for `AccountTxnId`, for more than 1,000 touched offers |
| `XahauQuoteNotExactException` | `XahauQuote Quote`, `IReadOnlyList<XahauReservation> Reservations` | `RequireExact`, `RequireSuccess` |
| `XahauQuoteNotSuccessfulException` | `XahauQuote Quote`, `string EngineResult` | `RequireSuccess` |
| `XahauMarketLoadException` | `string? Command` | an answer for another ledger or object, or for a ledger that is not validated |

`ArgumentException` that names the field: `Fee` missing, `Sequence` and `TicketSequence` both missing. `XahauTransactionException`: what the wallet would not sign.

`XahauAmount` (existing) gets `<`, `>`, `<=`, `>=`: `ArgumentNullException` for `null`, `ArgumentException` for another asset.

### Three programs

They are compiled by CI in `Tests/Xahau.Tests/QuoteSamples.cs` from task 4.1 on, and run on the stand in task 4.9 and 6.1. The example of section 6 is the first with the two steps apart.

```csharp
// 1. Take what the book offers, with a limit for everything that it can cost.
OfferCreate offer = await client.Autofill(draft, options);
XahauOfferQuote quote = (await client.QuoteAsync(offer)).RequireSuccess();
if (quote.MostSpent <= limit)
    await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);

// 2. Replace two offers of one's own in one ledger.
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
if (paths.Best is { IsDeliveredInFull: true } best)
    await client.SubmitAndWait(best.Transaction, wallet, submitOptions);
```

---

# Stage 1. One engine in two libraries

### Task 1.1: The program that compares engines

**Files:** Create `Tools/EngineCompare/EngineCompare.csproj`, `Program.cs`, `Worlds.cs`, `ResultText.cs`; `.ci-config/compare-engines.sh`, `.ci-config/engine-expected-differences.txt`. Modify `.github/workflows/dotnet.test.yml`.

**Interfaces:** Produces the CI job `engine-compare` and the gate **compare**. The project follows `Tools/CodecCompare`: `-p:PublishedXrpl=<version>` takes the package, `-p:EngineRoot=<checkout>` the sources. It uses public API only, because the same program is built against both.

```text
EngineCompare run <seed> <cases> <results.tsv>     one line per case: id, SHA-256 of the input, result text
EngineCompare alloc <results.tsv>                  bytes per call for books of 10, 100 and 1,000 offers
EngineCompare bench <times.tsv>                    time per call for the same books
```

- [ ] **Step 1:** In `dotnet.test.yml` add `feat/xahau-quoting` to `on.push.branches` and `on.pull_request.branches`, and to the condition `github.base_ref == 'release'` of `integration-shard`, `integration-xahau`, `release-dry-run` and `integration`. Task 6.3 takes it out.
- [ ] **Step 2:** `Worlds.cs` makes inputs from `new Random(seed)` alone. 20,000 cases, each with a snapshot, two transactions, the second on `SnapshotAfter` of the first, and a rule set. The id begins with its class, so that a difference can be named:

| Class | Share | Contents |
| --- | --- | --- |
| `offer` | 30 % | one or two books, 1 to 60 offers, tick sizes, transfer rates 0 to 100 %, every combination of the four flags, expired and unfunded offers, own offers in the book |
| `bridge` | 15 % | token against token with both books to XRP |
| `pay` | 25 % | default path and 1 to 4 paths, `SendMax`, `DeliverMin`, partial, limit quality, direct XRP, a new destination |
| `lines` | 10 % | freezes, `RequireAuth`, `NoRipple`, `QualityIn/Out`, limits at the edge |
| `amm`, `mpt`, `domain` | 5 % each | pools beside books, MPT books, domain and hybrid offers |
| `reserve` | 5 % | senders within three reserves of nothing, tickets, an offer to cancel |

  Rule sets, in turn: none given (`null`), the newest, those of XRPL mainnet, all of them off. Beside the cases, 100,000 calls of the public arithmetic: `XrplAmountMath`, `XrplQuality`, `OfferCrossing.MulRatio`, `LedgerAmountGrid`; and 500 calls of `PathFinding` on the worlds of `pay`.
- [ ] **Step 3:** `ResultText` writes everything public of a result with invariant culture, amounts as mantissa and exponent: code, paid, received or delivered, placed rest, offers with reason and filled parts, pools, balance changes, lines, MPTokens, fills, passes, `NeedsDeeperBooks`, and the whole of `SnapshotAfter`. An exception is its type name.
- [ ] **Step 4:** The script builds both sides outside the repository, each from its own copy, so that they share no `obj`. It fails when the hashes of an input differ, since then nothing was compared; when a line differs and its id is not in `engine-expected-differences.txt`; and when an id there does not differ. The published version is the newest `Xrpl` on nuget.org. The file starts with the cases of class `reserve` that the correction before this feature changed, with that reason in its first line; it is emptied when a version with the correction is published.
- [ ] **Step 5:** Allocations: warm up with 200 calls, then the median of 101 calls by `GC.GetAllocatedBytesForCurrentThread`. Gate for each size: new ≤ published + 1,024. Second gate: the difference at 1,000 offers is at most 64 bytes above that at 10.
- [ ] **Step 6:** Time is measured by hand at the end of tasks 1.3, 2.4 and 3.4: published, new, published again, in turns, at least ten rounds. The limit is the larger of 5 % and twice the difference between the two published medians. The table goes into the pull request.
- [ ] **Step 7:** Show that it finds something. In a throwaway commit change `MulRatio` to round the other way, and in another one swap two removal reasons; both runs have to fail and name cases. Links in the pull request, commits removed.
- [ ] **Step 8:** Commit `test(amounts): compare the engine with the published one`.

**Gate:** `engine-compare` is green on the unchanged engine in less than ten minutes, and red in both runs of step 7.

### Task 1.2: The split inside `Xrpl`

The trial has shown a way, and its patch comes with this task. It is a description, not a source: every hunk is made anew against the present code, and each difference from the patch is explained in the pull request.

**Files:** Create `Xrpl/Amounts/XrplAmount.Currency.cs`, `Xrpl/Amounts/Dex/OfferCreateCrossing.Models.cs`, `PaymentFlow.Models.cs`, `DexIds.cs`, `Xrpl/Sugar/LedgerRules.Node.cs`. Modify the files they are taken out of, and every file with `?? new LedgerRules()`.

**Interfaces:** Produces, all `internal`, in the namespaces of today:

```csharp
partial class OfferCreateCrossing
{
    internal sealed class Order { /* Account, TakerPays, TakerGets, Fee, OfferOrderFlags Flags, Sequence, OfferSequence, TicketSequence, Expiration, DomainId */ }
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
- [ ] **Step 2:** Every `?? new LedgerRules()` in the files that task 1.3 shares becomes `?? LedgerRules.WhenNotGiven()`. None is left: a test in `Tests/Xrpl.Tests` searches the sources for `new LedgerRules()` in the shared list from task 1.3 on.
- [ ] **Step 3:** `LedgerRules.WithMPTokensV2` uses `MemberwiseClone`. A test sets every property, public and internal, to a value that is not its default, and compares after `WithMPTokensV2`, `WithRounding` and `OutsideOfTransaction`.
- [ ] **Step 4:** Nine `cref` in shared documentation name members that only `Xrpl` has. They get a `#pragma warning disable CS1574` of their own with the reason.
- [ ] **Step 5:** Commit `refactor(amounts): take the client out of the engine`.

**Gate:** **unit**, **compare**, the job `compatibility`, and strict API comparison (`Microsoft.DotNet.ApiCompat.Tool`, attributes and parameter names) of `Xrpl.dll` before and after: no difference. The XML documentation of public members is the same text.

### Task 1.3: Links and the test project

**Files:** Create `Xrpl.Engine.Shared.props`, `Xahau/Engine/Common.cs`, `EngineSeams.cs`, `Tests/Xahau.Engine.Tests/` with `TestUEngineLinks.cs`, `PublicTypes.txt`. Modify `Xahau/Xahau.csproj`, `Xrpl/Xrpl.csproj` (import only), `XrplCSharp.sln`, the shared files.

**Interfaces:** Consumes the partials of 1.2. Produces the engine as internal types of `Xahau`, `InternalsVisibleTo` for `Xahau.Engine.Tests` and `XahauReplay`, and two item groups in the props file: `SharedEngineFile` and `XrplOnlyEngineFile`.

- [ ] **Step 1:** Shared are the files of `Xrpl/Amounts` but `DexSnapshotLoader.cs`, `Paths/*` and the partials of 1.2; and `LedgerRules.cs`, `AmmFormulas.cs`, `AssetRounding.cs` of `Xrpl/Sugar`. Each begins with `#nullable disable`, and each type in it has the `#if XAHAU_ENGINE internal #else public #endif` when it is public. `Xahau.csproj` gets the constant and the `LangVersion` of `Xrpl`.
- [ ] **Step 2:** `Common.IssuedCurrency` as an internal twin with the full name of the one in `Xrpl` and the same meaning of `IsXrp` and `IsMpt`. `DexIds.Offer` calls `LedgerIds.Offer`; the other two throw `NotSupportedException`. `LedgerRules.WhenNotGiven` throws `InvalidOperationException`.
- [ ] **Step 3:** `Xahau.xml` is packed without the members of `Xrpl.*`, which nobody can call. An MSBuild step after the build removes them; `check-packages.py` fails on one that is left.
- [ ] **Step 4:** Tests:

| Test | Asserts |
| --- | --- |
| `TestUEveryFileOfTheEngine_IsInOneOfTheTwoLists` | the files on disk under `Xrpl/Amounts` equal the union of both lists, and the lists have no common entry; the three files of `Xrpl/Sugar` are in the first |
| `TestUPublicTypes_AreTheRecordedOnes` | the exported types of `Xahau.dll` equal `PublicTypes.txt`; none is in a namespace that begins with `Xrpl.` |
| `TestUSharedFiles_KeepTheRules` | each has `#nullable disable`; every `#if` is `#if XAHAU_ENGINE`; none names `Xrpl.Client`, `Xrpl.Models` but `Xrpl.Models.Common.Common`, or `Xahau` |
| `TestURulesHaveToBeGiven` | `XrplQuality.FromAmounts(a, b)`, `OfferCreateCrossing.Run(s, o, null)` and `PaymentFlow.Run(s, p, null)` throw `InvalidOperationException` |
| `TestUAnOfferCrosses` | 10 USD for 10 XAH against one offer: `tesSUCCESS`, nothing placed, both balances |
| `TestUIssuedCurrency_IsTheTwin` | reads both sources: the same properties and the same bodies of the methods |

- [ ] **Step 5:** Commit `feat(xahau): the payment engine, compiled from the files of Xrpl`.

**Gate:** as 1.2, for both libraries; the public API of `Xahau` is unchanged; no new warnings; **packages**.

### Task 1.4: Versions, release checks, watched sources

**Files:** Modify `Xrpl/Xrpl.csproj`, `Xahau/Xahau.csproj`, `.ci-config/release-dry-run.sh`, `check-packages.py`, `check-watched-sources.sh`, `xahau-watched-sources.txt`, `.github/workflows/protocol-watch.yml`, `CLAUDE.md`, `CHANGES.md`.

- [ ] **Step 1:** `Xrpl` gets the next minor version; `Xahau` too, unless 1.0.0 is not published yet. `check-packages.py` fails when a file of `SharedEngineFile` differs from the last release tag and the version of either package is already on nuget.org. The warning of `release-dry-run.sh`, which looks at the directory of a project, counts the linked files as well.
- [ ] **Step 2:** `check-watched-sources.sh` reads the shared files too, but only citations that name `xahaud`: the others cite `rippled` and belong to `engine-watch`. The form is `xahaud: View.cpp:302`. A test with a shared file that cites an unlisted one is red.
- [ ] **Step 3:** Add to the watched sources, each checked to exist at the pin: `src/xrpld/app/paths/Flow.cpp`, `RippleCalc.cpp`, `Credit.cpp`; `src/xrpld/app/paths/detail/XRPEndpointStep.cpp`, `StrandFlow.h`, `StepChecks.h`, `Steps.h`, `AmountSpec.h`, `FlatSets.h`; `src/xrpld/ledger/detail/View.cpp`, `ReadView.cpp`, `PaymentSandbox.cpp`, `ApplyStateTable.cpp`; `src/xrpld/ledger/View.h`; `src/xrpld/app/tx/detail/OfferStream.cpp`, `BookTip.cpp`, `Offer.h`; `src/xrpld/app/misc/CanonicalTXSet.cpp`; `src/libxrpl/protocol/IOUAmount.cpp`, `Quality.cpp`, `Rules.cpp`; `src/libxrpl/basics/Number.cpp`; `include/xrpl/basics/Number.h`; `include/xrpl/protocol/XRPAmount.h`. `CreateOffer.cpp`, `Payment.cpp`, `Transactor.cpp`, `applyHook.cpp`, `STAmount.cpp`, `UintTypes.h` are there.
- [ ] **Step 4:** `follow_up` of `engine-watch` says that the files are shared and that a port is tested for both networks. `CLAUDE.md`: the shared engine, its rules, where new files are listed.
- [ ] **Step 5:** Commit `ci: shared engine files in releases and watches`.

**Gate:** **packages**; `check-watched-sources.sh`; `protocol-watch` started by hand with `dry_run`.

---

# Stage 2. Rules and arithmetic

### Task 2.1: The table of amendments

**Files:** Create `Xahau/Protocol/xahaud/features.macro`, `Xahau/Protocol/amendments.json`, `Tools/XahauProtocol/AmendmentTable.cs`, `Xahau/Engine/AmendmentClasses.cs`, `Tests/Xahau.Tests/TestUAmendmentClasses.cs`. Modify `Tools/XahauProtocol/Program.cs`, `ProtocolSources.cs`, `.ci-config/xahau-release-watch.sh`.

**Interfaces:** Produces

```csharp
internal enum AmendmentClass { NoEffect, Rule, AssumedOn, Unsupported }
internal sealed record AmendmentEntry(string Name, string Id, AmendmentClass Class, bool Retired, string Reason);
internal static class AmendmentClasses
{
    internal static IReadOnlyList<AmendmentEntry> All { get; }                 // 127 at this pin
    internal static AmendmentEntry? Find(string id);
}
```

**How it is made and kept.** `XahauProtocol table` reads the copy of `features.macro` and writes `amendments.json`: name, id (SHA-512Half of the name), `supported`, `retired`, and `askedIn`, the files below that ask for it with `enabled(...)`. The class and the reason are written by hand in `AmendmentClasses.cs`, because they are a judgement. When the pin moves, the pull request of the watch brings the new `amendments.json`, and the test is red until somebody has classified what is new.

The files that are searched: `src/xrpld/app/paths/**`, `src/xrpld/ledger/**`, `src/xrpld/app/tx/detail/` with `Transactor.cpp`, `Payment.cpp`, `CreateOffer.cpp`, `OfferStream.cpp`, `Offer.h`, `apply.cpp`, `applySteps.cpp`, `InvariantCheck.cpp`; `src/xrpld/app/hook/detail/applyHook.cpp`; `src/libxrpl/protocol/`.

The classes of what these sources ask in offers and payments. Whoever does the task reads each place again; a change of this table is a change of the plan.

| Class | Amendments, with the place |
| --- | --- |
| `Rule` | `fixUniversalNumber` (`Transactor.cpp:2233`): arithmetic. `PaychanAndEscrowForTokens` (`View.cpp:367`): locks. `fixReducedOffersV2` (`Offer.h:258`), `fixFillOrKill` (`StrandFlow.h:862`): the engine has them. `XahauGenesis`, `DeletableAccounts` (`ledger/View.h:1273-1284`): the first `Sequence` of a new account |
| `AssumedOn`: refuse when off | `Flow` (`RippleCalc.cpp:62`), `FlowCross` (`BookStep.cpp:741`, `CreateOffer.cpp:946`), `FlowSortStrands` (`StrandFlow.h:450`), `fix1515` (`BookStep.cpp:87`), `fix1781` (`XRPEndpointStep.cpp:364`), `fixQualityUpperBound` (`DirectStep.cpp:846`), `fixRmSmallIncreasedQOffers`, `fixReducedOffersV1` (`OfferStream.cpp:157,186`; `Offer.h:241`), `fix1578`, `ImmediateOfferKilled` (`CreateOffer.cpp:1208,1218`), `DepositAuth`, `DepositPreauth` (`Payment.cpp:392-396`), `fixSTAmountCanonicalize` (`Transactor.cpp:2232`), `TicketBatch` (`Transactor.cpp:770`), `Hooks` (`CreateOffer.cpp:172`: `OfferID`), `XRPFees`: the reserves in drops in `FeeSettings` |
| `AssumedOn`, retired: accepted when the entry does not list them | `TickSize`, `fix1373` |
| `Unsupported`: refuse when on | `AMM`; `OwnerPaysFee` (`RippleCalc.cpp:96`) |
| `NoEffect`, although asked there | `IOUIssuerWeakTSH`: only which hooks run afterwards, and we name the larger set. `NamedHooks`: such hooks count as listening. `BalanceRewards`, `IOURewardClaim`, `fix240819`: counters of the reward, no balance. `Touch`, `fixProvisionalDoubleThreading`, `fixCheckThreading`, `fixPreviousTxnID`: threading and metadata. `fixTakerDryOfferRemoval`: the crossing code from before `FlowCross`. `DeepFreeze`, `Clawback`, `ZeroB2M`, `InvariantsV1_1`, `fixIOULockedBalanceInvariant`, `fixNFTokenPageLinks`, `PWALoader`: checks after the engine or other transactions; the flags of a deep freeze are read without asking. `MPTokensV1`, `Credentials`, `PermissionedDomains`: only for fields that no class of the library has. `JsonTx`, `OnChainManifests`, `Import`, `RequireFullyCanonicalSig`, `fixMasterKeyAsRegularKey`: how a transaction is signed and numbered in forms that the wallet does not make. `RNG`, `Cron`, `ExtendedHookState`, `HooksUpdate1`, `fixXahauV3`, `fixHookAPI20251128`, `fix20260929`, `fix20261005`, `EscrowDestinationCancel`, `PriceOracle`, `XChainBridge`, `DID`: hooks and other types. `fixPageCap`: a directory of more than 262,144 pages. `AMMClawback`: nothing without `AMM`. `fixInnerObjTemplate`: only with `AMM` |
| `NoEffect`, not asked there | every other name of `features.macro`, with the reason "not asked in offers and payments" |

- [ ] **Step 1:** Tests: names and ids of `All` equal those of `amendments.json`; every amendment of `source.json` is among them; `retired` agrees with `source.json`; an entry whose `askedIn` is not empty has a reason other than "not asked in offers and payments", and the other way round; every reason is there; the amendments that `source.json` calls enabled contain no `Unsupported`, and all of `AssumedOn` that is not retired is enabled, so that mainnet is not refused.
- [ ] **Step 2:** `table --check` compares `features.macro` with the pinned commit, as it does for the other copies.
- [ ] **Step 3:** Show that a new one is noticed: a copy of `features.macro` with one more line gives a red test that names it. Commit `feat(xahau): what each amendment means for a quote`.

**Gate:** **unit**; `dotnet run --project Tools/XahauProtocol -- table --check`.

### Task 2.2: Rules

**Files:** Modify `Xrpl/Sugar/LedgerRules.cs`. Create `Xahau/Engine/EngineRules.cs`, `Tests/Xahau.Engine.Tests/TestUEngineRules.cs`.

**Interfaces:** Consumes `AmendmentClasses`. Produces

```csharp
partial class LedgerRules   // shared, all false for the XRP Ledger
{
    internal bool AmountsBeforeNumber { get; init; }   // the arithmetic without fixUniversalNumber
    internal bool LockedBalances { get; init; }        // PaychanAndEscrowForTokens
    internal bool LayeredDebits { get; init; }         // debits of a line for each layer
    internal NumberRounding AmountRounding { get; }    // TowardsZero with AmountsBeforeNumber, else AmbientRounding
}
internal sealed record EngineRules(LedgerRules Rules, bool GenesisSequence, bool LedgerSequenceForNewAccounts,
    IReadOnlyList<string> Accepted)
{
    /// Throws XahauQuoteUnsupportedException with every amendment that stands in the way, not only the first.
    internal static EngineRules From(IReadOnlyCollection<string> enabledIds, IReadOnlyCollection<string> acceptedIds);
}
```

- [ ] **Step 1:** `From` sets every `FixCleanup*`, `FixAMM*`, `MPTokensV2`, `LargeNumbers` and `LendingProtocolV1_1` to `false` and `LayeredDebits` to `true` always: the node keeps debits by layer whatever its arithmetic is.
- [ ] **Step 2:** Tests, one row each: the amendments of `source.json` that are enabled give `AmountsBeforeNumber`, `LockedBalances`, `FixReducedOffersV2`, `FixFillOrKill`; with `fixUniversalNumber` added `AmountsBeforeNumber` is off; without `PaychanAndEscrowForTokens` no locks; without `FlowCross` refused and named; without `TickSize` accepted; with `AMM` refused, and accepting its id does not help, because the library knows that it cannot do it; with an unknown id refused, and accepted by its id in either case of letters; with `AMM` and an unknown one both are named; an accepted id that is not enabled is not in `Accepted`.
- [ ] **Step 3:** The exception type of the public API is made here. Commit `feat(xahau): rules of a ledger from its amendments`.

**Gate:** **unit**, **compare**.

### Task 2.3: Vectors and the old arithmetic

**Files:** Create `Tools/XahauArithmetic/` (`extract.py`, `main.inc`, `stubs/`, `README.md`, `run.sh`), `Tests/Xahau.Engine.Tests/Fixtures/arithmetic.txt.gz`, `TestUArithmetic.cs`. Modify `Xrpl/Amounts/XrplAmountMath.cs`, `XrplQuality.cs`, `OfferCrossing.cs`.

**Interfaces:** Consumes `LedgerRules.AmountsBeforeNumber` and `AmountRounding`. Produces no new names; `XrplAmountMath.Add` and `Multiply` branch on the rule.

- [ ] **Step 1:** The generator of the trial becomes the tool: `extract.py` cuts the functions out of the sources at the pinned commit unchanged, `run.sh` compiles them in a container pinned by digest and writes the vectors, 2,000 rounds for each state of the switch. Operations: `mulRound`, `mulRoundStrict`, `divRound`, `divRoundStrict`, `divide`, `multiply`, `add`, `subtract`, `iouAdd`, `getRate`, `ceilIn`, `ceilInStrict`, `ceilOut`, `ceilOutStrict`, `composed`, `mulRatio`.
- [ ] **Step 2:** Added on purpose, not by chance: sums whose result is 9, 10 and 11 units, of both signs; operands 1, 15, 16 and 17 exponents apart; results at both ends of the range of mantissa and exponent; native results from fractions of 0.4, 0.5 and 0.6 drops.
- [ ] **Step 3:** Left out and counted in the file: native times native with a product above 10^17 drops, which no offer or payment computes. No other line may be left out.
- [ ] **Step 4:** Write `TestUVectors`: every line gives the result in the file, `!error` for an exception. Run it. Expected: FAIL with the switch off, PASS with it on.
- [ ] **Step 5:** Implement. An amount is *built* by cutting; `Add` aligns the smaller exponent to the larger one by cutting before it adds, and a result of 10 units or less is zero (`xahaud: IOUAmount.cpp:130-172`); `Multiply` is the product divided by 10^14, plus 7, cut (`STAmount.cpp:1205-1275`); `Divide`, `MulRatio` and `FromAmounts` build with `AmountRounding`; the strict division builds by cutting. The rounding of `Number` itself does not change.
- [ ] **Step 6:** `TestUPlacedOffers`: the quality of the 4,728 offers of the trial, recorded as a fixture with ledger and hash, equals the last 16 digits of their `BookDirectory`, tick sizes included; at least 1,500 of them differ under `Number`, so that the test can fail.
- [ ] **Step 7:** Commit `feat(amounts): token arithmetic from before Number`.

**Gate:** both tests, **unit**, **compare**.

### Task 2.4: Debits for each layer

**Files:** Modify `Xrpl/Amounts/Dex/DexView.cs`. Create `Tests/Xahau.Engine.Tests/TestULayeredDebits.cs`.

**Interfaces:** Consumes `LedgerRules.LayeredDebits`. `DexView.Spendable(HoldingKey)` keeps its signature.

- [ ] **Step 1:** As in `xahaud: PaymentSandbox.cpp:21-245`: each `DexView` keeps for a line the debits of both sides and the balance before its first debit. `ApplyTo` adds them to those of the parent and keeps the parent's first balance. `Spendable` goes from the view to its parents, adds the debits in that order, and takes the smallest of the amount now, the outermost first balance less the sum, and every first balance on the way. Without an entry in any layer there is no limit but the amount now.
- [ ] **Step 2:** Tests with amounts of 16 digits, calculated from the node's function by hand and written with the steps: one layer, two, three; a sum whose order shows (10^16, then 1, then 9 at the same exponent); a line credited and debited in turn; a layer that is thrown away leaves nothing; the issuer's side.
- [ ] **Step 3:** With the rule off the dictionary is never made: a test counts allocations of a crossing with 100 offers before and after, equal.
- [ ] **Step 4:** Commit `feat(amounts): debits of a line by layer`.

**Gate:** **unit**, **compare**, the timing of 1.1.

### Task 2.5: Records from the node's own tests

A task of its own that nothing waits for. It is given three working days. What it does not reach by then is replaced by the fallback at its end.

**Files:** Create `Tools/XahauNodeRecords/record.patch`, `README.md`, `.github/workflows/xahau-node-records.yml` (started by hand only), `Tests/Xahau.Engine.Tests/Fixtures/NodeRecords/*.jsonl.gz`.

**Interfaces:** Produces files of lines, one file for each test suite and state of the arithmetic:

```json
{"case":"Flow_test/testDirectStep/3","kind":"begin","amendments":["..."],"parentCloseTime":0,"entries":{"<index>":"<hex>"}}
{"case":"...","kind":"tx","n":1,"blob":"<hex>","result":"tesSUCCESS","seq":5,"parentCloseTime":0,"changed":{"<index>":"<hex>"},"deleted":["<index>"]}
{"case":"...","kind":"close","parentCloseTime":0,"changed":{},"deleted":[]}
```

The state before a transaction is the beginning with every change since: objects are written once and not for each transaction.

- [ ] **Step 1:** The patch touches only the test framework (`src/test/jtx`): `Env::submit` and `Env::close` compare the open ledger before and after, and `supported_amendments()` leaves out `fixUniversalNumber` when `XAHAU_RECORD_LEGACY=1`. The code of the node itself is not changed; the workflow fails when the patch touches a file outside `src/test`.
- [ ] **Step 2:** Suites: `Flow`, `Offer`, `CrossingLimits`, `ReducedOffer`, each in both states. An assertion of a suite that fails because of the switch does not matter: the records say what the node did, and nothing says what it should have done. The number of these is in the README.
- [ ] **Step 3:** The build runs in the workflow, in the container of the upstream build scripts, with a cache of the compiler between runs, so that a build that is cut off after the six hours of a job goes on in the next. At most three runs. A larger machine is not rented.
- [ ] **Step 4:** Check without the engine: the changes of each case add up to the entries at the next `begin` or `close`; at least 1,000 crossings or token payments in each state. Files together at most 15 MB; above that `CrossingLimits` keeps every tenth case.
- [ ] **Step 5:** Commit `test(xahau): what the node does in its own tests`.

**Fallback.** If there is no build after three runs or three days: the pull request holds the patch, the workflow and what stopped it; task 3.5 is dropped; group G is added to the table of task 4.8; the replay of stage 5 counts 3,000 transactions instead of 1,000. The decision is written into this plan.

---

# Stage 3. What Xahau does differently

### Task 3.1: Currency

**Files:** Create `Xahau/Engine/EngineCurrency.cs`, `Tests/Xahau.Engine.Tests/TestUEngineCurrency.cs`. Modify `Xrpl/Amounts/Dex/OfferCreateCrossing.cs` (`IsBadCurrency`).

**Interfaces:** Produces

```csharp
internal sealed class EngineCurrency   // one per quote; remembers how the caller spelled each code
{
    internal XrplAmount In(XahauAmount amount);            // XAH -> the marker "XRP" without issuer; a token -> 40 upper-case digits
    internal PathElement In(XahauPathStep step);           // an element XAH -> the marker
    internal XahauAmount Out(XrplAmount amount);           // back, in the spelling of the transaction, else in that of the ledger
    internal static string Code(string currency);
}
```

- [ ] **Step 1:** Tests:

| Input | Expected |
| --- | --- |
| `XAH` 1,000,000 drops, there and back | equal |
| token `XRP`, in a book, as a line, in a path with and without issuer given | an ordinary token; its book crosses; never native |
| `USD` and `0000000000000000000000005553440000000000` of one issuer in one offer | the same asset: `temREDUNDANT`, unless the wallet refuses it earlier |
| `USD` in the transaction, digits in the ledger | results say `USD` |
| digits in the transaction, `USD` in the ledger | results say the digits |
| digits in lower case | the same asset as in upper case |
| `usd` and `USD` | two assets |
| a code whose three letters are `xah` in any case | a `XahauAmount` of `XAH` with an issuer cannot be made; the other spellings give `temBAD_CURRENCY` for an offer and for a payment |
| a code of 160 bits that is no ISO code | goes through unchanged |
| a value of 16 digits at both ends of the exponent; a negative balance | equal after there and back |

- [ ] **Step 2:** The engine compares codes as text, so nothing may reach it that has not gone through `In`. Tests build the engine's input through this type only.
- [ ] **Step 3:** `IsBadCurrency` keeps its meaning for `Xrpl`; the check for `XAH` is made in the layer of `Xahau`, by the bytes, as `UintTypes.h:99-158` does. Commit `feat(xahau): currencies at the edge of the engine`.

**Gate:** **unit**, **compare**.

### Task 3.2: Locks

**Files:** Modify `Xrpl/Amounts/Dex/DexSnapshot.cs`, `DexView.cs`, `SnapshotRoll.cs`. Create `Tests/Xahau.Engine.Tests/TestULocks.cs`, `TestUSnapshotCopies.cs`.

**Interfaces:** Produces `internal XrplAmount? DexTrustLine.LockedBalance { get; init; }`, from the side of `Account`, with the sign of the balance.

- [ ] **Step 1:** As in `xahaud: View.cpp:302-402`: the lock is taken off the amount now, before the limit by debits; a result below zero or above the amount is zero. That holds from both ends of the line: for the issuer, whose balance is negative, it gives zero, so a step from issuer to holder starts from zero and not from what is owed (`DirectStep.cpp:474-487`), while `check` still sees the full balance (`:443-456`).
- [ ] **Step 2:** Tests, from both ends and for a line stored with either account first: an owner with a lock smaller than, equal to and above what his offer gives; a sender; an issuer that pays a holder with a lock, with the limit reached and not reached; a payment through a holder with a lock; `BalanceOf` still shows the whole balance.
- [ ] **Step 3:** `TestUSnapshotCopies`: by reflection, every property of `DexTrustLine`, `DexAccount`, `DexOffer` and `DexSnapshot`, internal ones included, gets a value of its own. Then an evaluation that changes the object in one other property, `SnapshotAfter`, `WithoutOffer`: every property is still there. A property that has no value in the test makes it fail, so that a new one cannot be forgotten.
- [ ] **Step 4:** Quote twice on `SnapshotAfter` with a locked line: the second sees the lock. Commit `feat(amounts): locked balances of a trust line`.

**Gate:** **unit**, **compare**.

### Task 3.3: `OfferID`, names of codes, new accounts

**Files:** Modify `OfferCreateCrossing.cs`, `SnapshotRoll.cs`, `DexSnapshot.cs`. Create `Xahau/Engine/EngineCodes.cs`, `Tests/Xahau.Engine.Tests/TestUOfferId.cs`, `TestUEngineCodes.cs`.

**Interfaces:** Produces `internal string Order.OfferId`; `internal uint? DexSnapshot.NewAccountSequence`, `null` in `Xrpl`, which then does what it does today; `internal static string EngineCodes.Of(string code)`.

- [ ] **Step 1:** `OfferID` as in `CreateOffer.cpp:73-90,175-197,1024-1045`. Rows: an own offer is cancelled and frees its reserve before the crossing, like one named by `OfferSequence`; one that does not exist is no error; someone else's gives `tecNO_PERMISSION`; another object with this id gives `tecNO_PERMISSION`; both fields give `temBAD_SEQUENCE`. The object may be of a type that the snapshot does not hold: `Order.OfferIdIsForeign` tells the engine.
- [ ] **Step 2:** `EngineCodes`: `tecNO_DST_INSUF_XRP` is `tecNO_DST_INSUF_NATIVE`; the five `temBAD_SEND_XRP_*` are `temBAD_SEND_NATIVE_*`. A test takes every code that the shared files can return, by reading the sources, and asserts that `EngineCodes.Of` gives a code of `definitions.json`.
- [ ] **Step 3:** A new account: with `GenesisSequence` its `Sequence` is the close time of the parent, or 1 when that is 0; else with `LedgerSequenceForNewAccounts` the ledger; else 1 (`ledger/View.h:1273-1284`). Three rows, read from `SnapshotAfter`.
- [ ] **Step 4:** Commit `feat(xahau): OfferID, codes and the first number of an account`.

**Gate:** **unit**, **compare**.

### Task 3.4: What the engine asked for

A result is exact only if everything it rested on was known. The engine says what it asked for; nobody has to guess it from the transaction.

**Files:** Modify `DexSnapshot.cs`, `DexView.cs`, `BookCrossingStep.cs`, `SnapshotRoll.cs`, `LedgerChanges.cs`. Create `Tests/Xahau.Engine.Tests/TestUEngineNeeds.cs`.

**Interfaces:** Produces, in the shared files and `null` in `Xrpl`:

```csharp
internal enum DexNeedKind { Account, Line, Book, EndOfBook }
internal sealed record DexNeed(DexNeedKind Kind, string First, string Second, string Currency, DexBook Book);
internal sealed class DexKnowledge   // immutable; belongs to a snapshot
{
    internal bool IsAbsent(string account);
    internal bool IsAbsent(string account, string peer, string currency);
    internal bool HasBook(IssuedCurrency takerPays, IssuedCurrency takerGets);
}
// DexSnapshot: internal DexKnowledge Knowledge { get; init; }
// OfferCrossingResult and PaymentFlowResult:
//   internal IReadOnlyCollection<DexNeed> Needs;             asked for, not there and not proven absent
//   internal IReadOnlyCollection<string> NativeReads;        accounts whose XAH or owner count was read to decide something
//   internal IReadOnlyList<FinalBalance> FinalBalances;      final values, not differences
```

- [ ] **Step 1:** Every lookup that finds nothing goes through one method, which records a need when there is a `Knowledge` and it does not prove absence. The empty issuer of the native currency is no need.
- [ ] **Step 2:** `NativeReads`: the XAH an account can spend, for a sender, an offer owner and a payment of XAH; the owner count, for the reserve of a placed offer. Charging the fee is not a read.
- [ ] **Step 3:** `SnapshotRoll` carries the knowledge on. A line that a transaction deletes is **proven absent** afterwards, and so is a book that it emptied and that was loaded whole.
- [ ] **Step 4:** Tests: a payment through three accounts whose middle line is unknown names that line; the same with the line proven absent gives the node's code and no need; an unknown book; the end of a loaded part, and the end of a whole book, which is none; a line deleted by the first transaction and asked for by the second is no need; `NativeReads` for a sender who sells XAH, for one who sells a token and places the rest, and for one who sells a token with `ImmediateOrCancel`, which reads none.
- [ ] **Step 5:** In `Xrpl` nothing is recorded and nothing allocated. Commit `feat(amounts): what a result rested on`.

**Gate:** **unit**, **compare**, the timing of 1.1.

### Task 3.5: The records replayed

**Files:** Create `Tests/Xahau.Engine.Tests/TestUNodeRecords.cs`, `NodeRecordReader.cs`, `Fixtures/NodeRecords/counts.json`.

**Interfaces:** Consumes the records of 2.5, `EngineRules`, `EngineCurrency`.

- [ ] **Step 1:** For each `tx` that is an `OfferCreate` or a `Payment`: the snapshot is made from the whole state before it, with every absence proven; the engine runs under the amendments of the case; code, every changed and deleted offer, line and account are compared with the record, both ways. Fields of an account: balance, owner count, sequence. Records of the open ledger use `parentCloseTime` of the line.
- [ ] **Step 2:** Not compared, each counted by reason: a case that section 5 refuses, such as one without `FlowCross` or `fixReducedOffersV1`; a transaction that the engine does not get, such as one with a code of `tel`; an emitted one. The numbers are fixed in `counts.json`; a test fails when they change. At least 1,000 compared in each state of the arithmetic.
- [ ] **Step 3:** A difference is a fault of the engine until the sources show otherwise. It is corrected here, behind a rule, with a small unit test of its own. No list of accepted differences.
- [ ] **Step 4:** Commit `test(xahau): the engine against the node's own tests`.

**Gate:** no difference; **unit**, **compare**.

---

# Stage 4. Market and quotes

### Task 4.1: Public values

**Files:** Create in `Xahau/Quotes/` every record, enum, options and exception type of the section "Public API"; `Tests/Xahau.Tests/QuoteSamples.cs`, `TestUQuoteValues.cs`. Modify `Xahau/Models/Common/XahauAmount.cs`, `PublicTypes.txt`.

- [ ] **Step 1:** The classes that later tasks fill exist with their signatures and throw `NotImplementedException`, so that `QuoteSamples.cs` with the three programs and the example of section 6 compiles. This is the check of the API: if a program does not compile or needs a cast, the API is changed here and in this plan.
- [ ] **Step 2:** Tests for `XahauAmount`: 1 XAH and 1,000,000 drops are equal, `<` and `<=` by value for mantissas and exponents apart, negative values; another issuer, another currency, XAH against a token: `ArgumentException`; `null` on either side: `ArgumentNullException`, also for `null <= null`; `USD` against its digits compares.
- [ ] **Step 3:** `XahauQuality`: the last 16 digits of a real `BookDirectory`; `IsBetterThan` for equal ones is `false` both ways; a text of another length throws.
- [ ] **Step 4:** Options: each limit outside its range throws `ArgumentOutOfRangeException` when it is set; `MaxBookDepth` below `BookDepth` when it is used.
- [ ] **Step 5:** `RequireExact` and `RequireSuccess` on quotes made by hand: no reservation; one that is accepted; two of which one is accepted, and the exception has only the other; `NotEnoughLoaded` in `accept` is an `ArgumentException`, because there is nothing to accept; `tecKILLED` passes the first and not the second.
- [ ] **Step 6:** Commit `feat(xahau): the types of a quote`.

**Gate:** **unit**.

### Task 4.2: The loader

**Files:** Create `Xahau/Quotes/Loading/LedgerReader.cs`, `MarketLoader.cs`, `MarketState.cs`, `Tests/Xahau.Tests/TestUMarketLoader.cs`, `ScriptedLedger.cs`. Fill `XahauMarket.LoadAsync`, `Base`, `ForLedger`, `Rules`, `BalanceOf`.

**Interfaces:** Consumes `EngineRules.From`, `DexKnowledge`, `DexNeed`. Produces

```csharp
internal interface ILedgerReader                         // everything at one ledger hash
{
    XahauMarketLedger Ledger { get; }
    Task<T?> EntryAsync<T>(XahauLedgerEntrySelector selector, CancellationToken token) where T : XahauLedgerEntry;  // null: proven absent
    Task<BookPart> BookAsync(XahauIssue takerPays, XahauIssue takerGets, int depth, CancellationToken token);
}
internal sealed record BookPart(IReadOnlyList<OfferEntry> Offers, bool IsWhole);
internal sealed class MarketState { /* the snapshot of the engine, its knowledge, hooks and definitions, tickets, EngineRules */ }
internal static Task<MarketState> MarketLoader.LoadAsync(ILedgerReader reader, IReadOnlyList<XahauTransaction> transactions, XahauMarketOptions options, CancellationToken token);
```

How it loads:

1. The hash of the ledger, from `ledger`. An answer without `validated: true` ends the load. Every later request has this hash.
2. `Amendments` and `FeeSettings`. The rules are decided **here**, before a book is read. A `FeeSettings` without the fields in drops, or an `Amendments` that is absent, is an amendment that is off.
3. What the transaction names: sender, destination, issuers, the ticket, the offer to cancel by `OfferSequence` or `OfferID`, the entry of `DepositPreauth` when the destination asks for it, the books of an offer and, for two tokens, both books to XAH.
4. The owners of the offers read: account and line of what the offer gives, line of what it asks for.
5. Then in rounds: run the engine on each transaction in turn, with a missing `Fee` as 0 and the next number of the account; load what `Needs` names; repeat until there is no need or a limit is reached. The path of a payment is never worked out a second time in the loader. At most 20 rounds.
6. `Hook` and the definitions of sender, destination, and of every loaded account with `lsfTshCollect`.

- [ ] **Step 1:** Books: `book_offers` with `limit` = depth up to 100; the raw `TakerPays`, `TakerGets` and `BookDirectory`; the node's funded amounts are not read at all. Above 100 the pages of the directory as in `DexSnapshotLoader`: the rest of the last page, then the next directory by `ledger_data` from a marker. The order inside a page is the order of `Indexes`.
- [ ] **Step 2:** Tests with a scripted ledger that answers from a dictionary of entries and records the requests:

| Test | Asserts |
| --- | --- |
| absent account, line, offer, ticket, hook (`entryNotFound`, answer with the hash) | proven absent |
| `lgrNotFound`, `tooBusy`, a lost connection, a time-out | the load ends with the client's exception; nothing counts as absent |
| an answer with another `ledger_hash`, with none, for another index, not validated | `XahauMarketLoadException` |
| a market with `AMM` | refused before `book_offers` was sent |
| 100 offers with depth 100, and 101 | whole in no case without looking further; 101 are read in order; whole after the last page |
| a book with two directories, the first with three pages | the order of the ledger |
| a depth of 50 on a book of 60 | `IsWhole` false; no request beyond |
| an offer that is not in the form of an offer, or of another book | `XahauMarketLoadException` |
| a payment through three accounts and two books | every line and book on it is loaded; the number of requests is recorded in the test |
| `MaxRequests` = 10 | ends without an exception, needs stay |
| `MaxParallelRequests` = 2 | never three open |
| cancellation in round 2 | `OperationCanceledException`, nothing more is sent |
| `Ledger` = `Current`, `Closed` | `ArgumentException` |
| two spellings of one currency | each book is asked for once |
| other types than offers and payments, an empty list | `ArgumentException` |

- [ ] **Step 3:** Stand test: a market with everything of `MarketState` compared, field by field, with `ledger_entry` in binary form, for a line with a lock, qualities, both freezes and authorizations seen from the high and the low account.
- [ ] **Step 4:** Commit `feat(xahau): load a market`.

**Gate:** **unit**, **stand**.

### Task 4.3: Quotes for offers

**Files:** Create `Xahau/Quotes/Loading/TransactionChecks.cs`, `Tests/Xahau.Tests/TestUOfferQuote.cs`. Fill `XahauQuote`, `XahauOfferQuote`, `Quote(OfferCreate)`, `QualityOf`.

**Interfaces:** Produces `internal static string? TransactionChecks.Refusal(XahauTransaction transaction, MarketState state)`, the code when the transaction is refused before the transactor is asked, else `null`.

- [ ] **Step 1:** The order of the node (`xahaud: applySteps.cpp:141-176`, `Transactor.cpp:708-925`), after the rules of the wallet: account missing, `terNO_ACCOUNT`; number: `tefPAST_SEQ`, `terPRE_SEQ`; ticket: `terPRE_TICKET` when its number is not below the account's, `tefNO_TICKET` when it is absent; `LastLedgerSequence` before `ForLedger`, `tefMAX_LEDGER`; a `Fee` above the balance, `terINSUF_FEE_B`, since it does not get past the open ledger; then the engine, which begins with `preclaim`. `AccountTxnId` set: `XahauQuoteUnsupportedException`. Whether the `Fee` is high enough is not judged, and the documentation says so.
- [ ] **Step 2:** `MostSpent` = `Spent` + `Placed.TakerGets` times the transfer rate of the issuer, rounded up, `MulRatio` of the engine. No rate for XAH, or when the sender is the issuer. Rows: rate 0; 0.25 % with 16 digits; sender is the issuer; nothing placed; XAH.
- [ ] **Step 3:** The rest of the mapping: final balances from the engine's view and never from differences; low and high account by the bytes of the account ids, not by the text of the addresses; `Spent` of XAH without the fee; every member that is `null` "unless `tesSUCCESS`"; the reasons of removal, where `NotInDomain` cannot occur and throws.
- [ ] **Step 4:** Rows that are easy to get wrong: `tecKILLED` with and without an unfunded offer; `tecINSUF_RESERVE_OFFER`; a rest that is placed with the quality of the offer before the crossing; expiry at close time minus one, equal, and plus one, for the own offer and for one in the book; more than 1,000 touched offers throws.
- [ ] **Step 5:** Review focus 2: on one market, a transaction with `LastLedgerSequence` = `Base.Index` gives `tefMAX_LEDGER`, with `Base.Index + 1` it is quoted; `ForLedger` of both. Review focus 4: an `ImmediateOrCancel` offer that is taken for a hundredth passes `RequireSuccess` with `IsFilled` false.
- [ ] **Step 6:** 16 threads quote 100 different offers on one market: every result equals the one computed alone. Commit `feat(xahau): quote an offer`.

**Gate:** **unit**.

### Task 4.4: Quotes for payments

**Files:** Create `Tests/Xahau.Tests/TestUPaymentQuote.cs`. Fill `XahauPaymentQuote`, `Quote(Payment)`.

- [ ] **Step 1:** Rows: XAH to an account, `Spent` and `Received` equal and without the fee; XAH that makes an account, `IsNew`, its number, and `tecNO_DST_INSUF_NATIVE` one drop below the reserve; `tecUNFUNDED_PAYMENT` at the edge: the balance **before** the fee has to be at least the amount plus the larger of reserve and fee (`Payment.cpp:556-575`), one drop to each side; `tecNO_DST`, `tecDST_TAG_NEEDED`; deposit authorization with, without and with the exception for a poor destination; a token through the issuer with a transfer fee, `Spent` with it; a book; `SendMax` one unit too small, `tecPATH_PARTIAL`; `DeliverMin`; `tfLimitQuality`; `tfNoRippleDirect`; a path of six with eight steps, and one step more refused by the wallet; the token `XRP` as a step; a payment to oneself through a book.
- [ ] **Step 2:** Review focus 4: `tfPartialPayment` that delivers a hundredth: `tesSUCCESS`, `IsDeliveredInFull` false, `Received` is what arrives.
- [ ] **Step 3:** Commit `feat(xahau): quote a payment`.

**Gate:** **unit**.

### Task 4.5: `After` and plans

**Files:** Create `Tests/Xahau.Tests/TestUMarketAfter.cs`. Fill `After`, `Applied`, `NextSequence`.

- [ ] **Step 1:** The table of section 7, one row per line and for each: XAH, owner count, number, ticket, lines, offers. In detail: `tecKILLED` removes the unfunded and the expired offers that were found and leaves the one named to cancel; `tecPATH_PARTIAL`, `tecPATH_DRY`, `tecUNFUNDED_OFFER`, `tecINSUF_RESERVE_OFFER`, `tecNO_PERMISSION` leave both; `tem`, `tef`, `ter` give a state equal to the one before, and `Applied` does not contain the transaction; an unknown result: reading `After` throws `InvalidOperationException`.
- [ ] **Step 2:** `Base`, `ForLedger`, `Rules` and the time stay. The placed offer can be crossed by the next transaction, after those of the same quality. The next one of the same account needs `NextSequence`; with the old number it gives `tefPAST_SEQ`. A second use of a ticket gives `tefNO_TICKET`.
- [ ] **Step 3:** A plan of ten, each on the `After` of the one before, equals the same ten computed on a snapshot made by hand from the results. Commit `feat(xahau): the market after a transaction`.

**Gate:** **unit**.

### Task 4.6: Hooks and reservations

**Files:** Create `Xahau/Quotes/Loading/HookListeners.cs`, `Tests/Xahau.Tests/TestUQuoteReservations.cs`.

**Interfaces:** Produces

```csharp
internal enum HookDirection { Outgoing, Incoming }
internal static bool HookListeners.Listens(InstalledHook hook, HookDefinitionEntry? definition, HookDirection direction, XahauTransactionType type);
internal static bool HookListeners.Collects(InstalledHook hook, HookDefinitionEntry? definition);
```

- [ ] **Step 1:** `Listens` in the order of `applyHook.cpp:852-868`: the mask by direction on the hook, `HookOn` on the hook, the two of the definition, else all but `SetHook`. Eight rows, one for each first hit and both directions. An empty position does not listen. A definition that was not loaded listens. `HookName` is not looked at.
- [ ] **Step 2:** Which reservation, when:

| Reservation | Rule |
| --- | --- |
| `NotEnoughLoaded` | `Needs` is not empty. Then `EngineResult`, amounts and lists are empty, `LoadedPart` is set, and no other reservation is given |
| `HookCanRefuse` | the hook of the sender (`Outgoing`) or of the destination of a payment (`Incoming`) listens, and `TransactionChecks` and `preclaim` did not refuse: a `tec` of `preclaim` runs no hook |
| `HookCanChangeReserve` | such an account is in `NativeReads`, **and** the result differs when its owner count is 0 or is higher by 256 times its `HookStateScale` (`Enum.h:405`): the quote is computed twice more, only in this case |
| `StateNotExact` | the quote is on an `After`, and an account of its `NativeReads` was uncertain there; or an earlier quote of the plan had `HookCanRefuse`, `HookCanChangeReserve` or `StateNotExact`, accepted or not |

- [ ] **Step 3:** `UncertainAccounts`: accounts with `lsfTshCollect` whose line changed its balance or which issue one that did, and whose hook listens (`Incoming`) and collects; and the accounts of `HookCanRefuse`, whose hooks can write state before and after the engine. The sender is not counted for the first reason. They stay uncertain for the rest of the plan.
- [ ] **Step 4:** Rows: no hook; a hook of the sender that listens to `Payment`, for an offer: none; the same hook with a `HookOn` that is zero; a destination of a payment; the issuer of a crossed token with a collecting hook: no reservation, in `UncertainAccounts`; the same without `lsfTshCollect`: nothing; an owner whose offer was only removed: nothing; `tecUNFUNDED_OFFER` of a sender with a hook: none; a sender with a hook who sells XAH far above the reserve, and near it; the second quote reads the XAH of an uncertain account, and does not.
- [ ] **Step 5:** Review focus 1: first quote with `HookCanRefuse`, accepted; second by another account, about other tokens: `StateNotExact`, names the hook's account, and `RequireSuccess(HookCanRefuse)` throws. Commit `feat(xahau): say when a quote is not exact`.

**Gate:** **unit**.

### Task 4.7: `QuoteAsync`

**Files:** Create `Xahau/Quotes/XahauQuoting.cs`, `Tests/Xahau.Tests/TestUQuoteAsync.cs`. Modify `MarketLoader.cs`: `internal static Task<MarketState> DeepenAsync(ILedgerReader reader, MarketState state, IReadOnlyCollection<DexNeed> needs, int depth, CancellationToken token)`.

- [ ] **Step 1:** Load; quote one after the other; while a quote has `NotEnoughLoaded`, load what it needs at the same hash, books at twice the depth, and begin again with the first. It ends without a need, at `MaxBookDepth` for each book that is needed, or at `MaxRequests`. `Fee` and number are checked before the first request.
- [ ] **Step 2:** Tests: a book of 130 offers that a transaction takes 120 of: one call, exact, every request with one hash; `MaxBookDepth` = 60: the quote has `NotEnoughLoaded` and `LoadedPart`; a plan whose second transaction needs more: the first is quoted again and equal; a plan that ends in an unknown quote has fewer entries than transactions; the ledger is gone at the node after the first round (`lgrNotFound`): the client's exception, no quote; a missing `Fee` and a missing number: nothing was sent.
- [ ] **Step 3:** Commit `feat(xahau): load and quote in one call`.

**Gate:** **unit**.

### Task 4.8: Stand, amounts and rules

**Files:** Create `Tests/Xahau.Tests/Integration/QuoteStand.cs`, `TestIQuoteOffers.cs`, `TestIQuotePayments.cs`, `TestIQuoteLines.cs`. Modify `xahau-expected-tests.txt`.

**Interfaces:** Produces `internal static Task<IReadOnlyList<XahauQuote>> QuoteStand.PredictAsync(IXahauClient client, params (Party Sender, XahauTransaction Transaction)[] plan)`. It fills in the transactions, loads through the public API, quotes, submits all before the ledger closes, and compares. The plan is tried again, up to five times, when it did not land in `ForLedger` or another transaction came between; then it fails.

The comparison is made with the metadata of the validated ledger and goes both ways: code, delivered amount, each offer with its remaining amounts and directory, each line, each account with XAH, owner count and number. A change that only one side has is a difference. For accounts in `UncertainAccounts` XAH and owner count are left out, and the test says which it expects there.

Group A to F are classes that mainnet cannot prove or shows too rarely. Amounts have 16 digits. "Both" means that the class is run with an offer and with a payment.

| Group | Cases |
| --- | --- |
| **A. Transfer fees** | rates 0.1 %, 0.25 % and 100 %; both; the issuer as sender, as owner of the offer and as destination; two issuers with different rates in one bridge; `MostSpent` compared with what a later transaction takes for the placed rest |
| **B. Locks** | a token escrow and a token channel; an owner, a sender and a holder in the middle of a path with a lock; the issuer pays a holder with a lock at and below the limit; a lock equal to the balance; released, and quoted again |
| **C. Rounding** | the plans of the trial: several offers in one crossing, one owner at three prices debited in several passes until nothing is left, sums whose digits are cut, offers of 1 drop and of 10 units; a test that the stand has `fixUniversalNumber` off |
| **D. Offers** | tick size 5 and 15 for buying and selling; each flag and `Passive` with `Sell`; `FillOrKill` with and without `Sell`, one unit short; a bridge that is better than the direct book, worse, and mixed; self-crossing; an own offer named by `OfferSequence` and by `OfferID`, someone else's, one that does not exist; `Expiration` before and after the parent's close time; the token `XRP` in a book, against a token and as a step of a path; a token in digits |
| **E. Lines** (review focus 3) | global freeze of either token; a line frozen by the issuer and by the holder; deep freeze of the buyer and of an owner; `RequireAuth` with, without and with a line that is not there; `NoRipple` on both sides of an account in a path; `QualityIn` and `QualityOut` of 99 % and 101 %; a limit that is reached; a line that is made and one that goes back to its defaults and is deleted; `tecNO_ISSUER` |
| **F. Payments** | deposit authorization, preauthorized, and the exception for a poor destination; a new account at the reserve; `DeliverMin` met and missed; `LimitQuality`; six paths; a path that visits a book twice, `temBAD_PATH_LOOP` |
| **G. Only when 2.5 failed** | the transactions of `CrossingLimits_test` with 1,000 offers in a book, and the scenarios of `ReducedOffer_test`, sent to the stand; at least 60 more cases |

- [ ] **Step 1:** `QuoteStand` with a case of its own that has to fail: the prediction with one digit changed. Then the groups, one method for each cell that is separated by a semicolon.
- [ ] **Step 2:** Commit `test(xahau): quotes against the stand`.

**Gate:** **stand**: every case equal, none with a reservation.

### Task 4.9: Stand, tickets, plans and hooks

**Files:** Create `TestIQuoteReserve.cs`, `TestIQuotePlans.cs`, `TestIQuoteHooks.cs`, `TestIQuoteSamples.cs`. Create `Tests/Xahau.Tests/Fixtures/Hooks/count.wat` and `count.wasm`: writes a new state entry for each transaction without needing a parameter, so that it also works after the engine. Modify the README there.

| Group | Cases |
| --- | --- |
| **H. Fee and reserve** | a sender of XAH who has exactly, one drop less and one drop more than fee, reserve and offer; the same for placing an offer, where the balance before the fee counts; a line that the crossing makes |
| **I. Tickets** | a used ticket frees a reserve that the crossing spends, that placing an offer needs, and does not help `preclaim`: `tecUNFUNDED_OFFER`; a ticket used twice; the id of an offer placed with a ticket |
| **J. Cancel** | a cancelled offer frees a reserve that the crossing spends, by `OfferSequence` and by `OfferID` |
| **K. A `tec`** | `tecKILLED` with an unfunded offer, an expired one and one to cancel; `tecPATH_PARTIAL` and `tecUNFUNDED_OFFER` with the same; each followed by a crossing in the same ledger that depends on what is left |
| **L. Plans** | two and three transactions of one sender; two senders on one book; the second takes what the first placed; program 2 of this plan, while one of the old offers was taken meanwhile |
| **M. Hooks of sender and destination** | `accept`: equal, `HookCanRefuse`; `reject`: the ledger has `tecHOOK_REJECTED` and the quote the reservation, for an offer, for the sender and for the destination of a payment; `state` that writes for a sender near the reserve: the quote has `HookCanChangeReserve`, and the ledger does differ; the same far from the reserve: equal but for the owner count; each form of the mask, with a hook that does not listen |
| **N. Hooks after the engine** | an issuer and an owner with `lsfTshCollect` and a collecting `count`: result and lines equal, the XAH of the account lower by its fee, its owner count higher, both named; without `lsfTshCollect`, without `hsfCOLLECT`: nothing differs and nobody is named; a second quote that sells the XAH of this owner has `StateNotExact` |

- [ ] **Step 1:** Write the groups. A case in M and N that expects a difference asserts the difference: otherwise the reservation would be proven by nothing.
- [ ] **Step 2:** `TestIQuoteSamples` runs programs 1 and 2 of `QuoteSamples.cs` as they are.
- [ ] **Step 3:** Commit `test(xahau): quotes with tickets, plans and hooks`.

**Gate:** **stand**.

### Task 4.10: The proof is tested

**Files:** Create `.ci-config/engine-mutations/*.patch`, `.ci-config/check-engine-mutations.sh`, `.github/workflows/engine-mutations.yml` (by hand).

- [ ] **Step 1:** One patch for each fault, applied alone: `Add` without aligning; `Divide` to nearest; `MulRatio` rounded the other way; the transfer fee of the second book of a bridge left out; expiry with `>` instead of `>=`; `LockedBalance` lost in `SnapshotRoll`; the lock ignored for the issuer's side; one sum of debits instead of layers; the reserve of a used ticket counted late; `tecKILLED` that removes nothing; another `tec` that removes an unfunded offer; `StateNotExact` never given; `entryNotFound` and `tooBusy` taken for the same.
- [ ] **Step 2:** For each the script runs **unit** and **stand** and expects a failing test, and writes which one. A fault that only one test finds gets a second one. A fault that none finds is a gap: the test is written here.
- [ ] **Step 3:** Commit `test: faults that the proof has to find`.

**Gate:** all are found; the table with the finding tests is in the pull request.

---

# Stage 5. Mainnet

### Task 5.1: The replay tool

**Files:** Create `Tools/XahauReplay/` (console: `Program.cs`, `Crawl.cs`, `Pick.cs`, `Replay.cs`, `AnswerStore.cs`, `Classes.cs`, `README.md`), `Tests/Xahau.Engine.Tests/TestUReplayTool.cs`.

**Interfaces:** Consumes `XahauMarket.LoadAsync` with `Ledger` and `ILedgerReader`. The state is loaded by the library and not by a script: the replay proves the loader too, and what it is compared with is the metadata alone. It connects with `XahauClient` over a WebSocket.

```text
XahauReplay crawl <node> <store> [--from <ledger>]    history of trading accounts; ledgers from 23,980,101 on
XahauReplay pick <store> <plan.json>                  chooses by class, with a fixed seed; writes the plan and no result
XahauReplay run <store> <plan.json> <report.md>       loads, quotes, compares
XahauReplay quality <store> <count>                   BookDirectory of placed offers
XahauReplay sample <store> <plan.json> <folder>       answers of chosen cases for the unit tests
```

What the scripts of the trial did otherwise, and what is decided before the run:

| Trial | Tool |
| --- | --- |
| start accounts from a file of the author | the issuers of the largest books at the start ledger, and `--account` |
| the state read by a script with a second version of the path rules | the loader of the library |
| depth of a book from the metadata of the transaction | `BookDepth` 50 and `MaxBookDepth` 400, as a user has them |
| emitted transactions left out after the first difference | left out from the start, by `EmitDetails`, and counted |
| a list of 23 amendment names | the `Amendments` entry of the ledger before, through the library |
| an account at most 6 times | at most 5 % of the run |
| answers in SQLite | a folder of compressed JSON lines, one for each ledger, nothing asked twice |

- [ ] **Step 1:** Left out, by these reasons and no others, each with its number: emitted by a hook; an earlier transaction of the ledger touched an object of the market **or a directory of one of its books**, made an object that was proven absent, or placed an offer in one of its books, unless the transaction is the first of its ledger; its rules are refused (section 5); its fields have no class in the library, or the wallet refuses it; the account limit. What is left out is decided from the plan and the state, before the engine's result is looked at.
- [ ] **Step 2:** Order for an exact quote: `run` first writes the prediction to the report file and only then reads the metadata.
- [ ] **Step 3:** The comparison is that of `QuoteStand`, moved to a file that both compile. Failed transactions are replayed too, with their code.
- [ ] **Step 4:** Pace: one request at a time, 200 ms between them, twice as long after each `slowDown` or `tooBusy`, stop after eight. The user agent is generic.
- [ ] **Step 5:** Tests: the rule for "touched before" with a line, a page of a book, a new offer, a new line, a first transaction; the same seed and store give the same plan; a changed digit is reported; the store never asks twice. Commit `feat(tools): replay transactions of mainnet`.

**Gate:** **unit**; the 142 transactions of the trial replayed, equal but for the emitted one, which is now left out.

### Task 5.2: The run and its sample

**Files:** Create `Tools/XahauReplay/runs/<date>.md`, `plan.json`, `Tests/Xahau.Engine.Tests/Fixtures/Replay/*.gz`, `TestUReplaySample.cs`.

- [ ] **Step 1:** The plan is committed **before** the run. 1,000 transactions, or 3,000 after the fallback of 2.5. At least 50 each: several offers in one crossing; token against token; an unfunded offer removed; a payment through a book; a book of the token `XRP`; placed without crossing; failed with a `tec`, at least five codes. At least 20 books deeper than 100 offers. The first look at `pick` shows what cannot be reached; that is written down before the run, not after it.
- [ ] **Step 2:** Run. **No difference is accepted among quotes without a reservation, and quotes with one are at most 5 %.** A difference stops the run: the cause is found, corrected in the engine or the loader with a unit test, and the whole plan runs again. A quote with `HookCanRefuse` is compared too, and its differences are listed apart.
- [ ] **Step 3:** 5,000 placed offers: the last 16 digits of `BookDirectory` equal `QualityOf`, tick sizes included.
- [ ] **Step 4:** The report has the counts by class, by code and by reason for leaving out; how often each reservation and each entry of `UncertainAccounts` stood; the largest depth needed; requests for each quote, median and highest. If more than 5 % needed a depth above 50, the default of `BookDepth` is raised and the plan runs again.
- [ ] **Step 5:** The sample: 60 cases, three or more of each class, the largest among them, at most 3 MB; the unit test feeds the recorded answers to the loader. Commit `test(xahau): replay of mainnet`.

**Gate:** the numbers of steps 1 to 3; the sample in **unit**.

---

# Stage 6. For users

### Task 6.1: `QuotePathsAsync`

**Files:** Modify `Xahau/Quotes/XahauQuoting.cs`. Create `XahauPathQuotes.cs`, `Tests/Xahau.Tests/TestUQuotePaths.cs`, `TestIQuotePaths.cs`.

- [ ] **Step 1:** The hash of the ledger first; `ripple_path_find` for this hash, with `SendMax` when the payment has one; then one market for the payment without `Paths` and with each `PathsComputed`; then a quote for each. `Transaction` of each is the payment with these paths, all else unchanged. The amounts in the answer of the node are not used: it computes them differently.
- [ ] **Step 2:** `ArgumentException`: `Paths` already set, since they would be thrown away; `SendMax` missing where the payment is not XAH for XAH or a token of the same issuer, since then nothing limits the price.
- [ ] **Step 3:** The order: exact successes by `Spent`, with equal ones in the order of the node and the default path first; then those with a reservation; then the others. With `tfPartialPayment` the largest `Received` comes first, then `Spent`. `tfNoRippleDirect`: the default path is not tried.
- [ ] **Step 4:** Tests: no alternatives, so only the default path; two alternatives that take the same offer, each quoted alone; an alternative that fails; the same path twice is quoted once; the answer of another ledger throws; `Best` is `null` when all fail or have a reservation. Stand: program 3 as it is; the predicted `Spent` and `Received` are those of the ledger. Another stand test compares the fee that the node asks for the payment without paths and with six; if they differ, the method asks for the fee of each alternative and this plan is changed.
- [ ] **Step 5:** Commit `feat(xahau): quote the paths that the node finds`.

**Gate:** **unit**, **stand**.

### Task 6.2: Guide and bot

**Files:** Create `DocFx/Xahau-Quotes-Guide.md` and its translation `Xahau-Quotes-Guide.ru.md`, as the other guides have. Modify `DocFx/toc.yml`, `README.md`, `Xahau/README.md`, `Examples/Xahau.Bot/`, `Tests/Xahau.Tests/QuoteSamples.cs`, `TestUReadme.cs`.

- [ ] **Step 1:** The guide, in this order: what a quote is not (section 6); the three programs; what a transaction itself can promise, `Amount` with `SendMax` for a payment, price and flags for an offer; `TakerGets` is no limit, `MostSpent` is; reservations and which can be accepted, with the price of accepting `HookCanRefuse`; plans: `Submit` for each, then `WaitForOutcome`; the order inside a ledger by number and then ticket, and that a `tec` can be tried again later in the same ledger, so that a plan with tickets has no certain order; after **any** `tec` the offer that was to be cancelled is still there; a market is about one ledger, so load again for the next; partial success; paths; amendments, `Majorities` and presets of a private node; what a request costs.
- [ ] **Step 2:** The bot gets a command `trade`: a buy offer with a limit, quoted in each ledger again, `RequireSuccess`, sent at most once for each ledger, `--dry-run` as the default. It reads the outcome and compares it with the quote; a difference is printed.
- [ ] **Step 3:** Every C# block of the guide is a method of `QuoteSamples.cs`; the test compares the texts. The bot runs against the stand in `TestIExampleBot`. A reader who has not worked on this writes program 2 from the guide alone; what he asks goes into the guide.
- [ ] **Step 4:** Commit `docs(xahau): quotes`.

**Gate:** **unit**, **stand**, DocFx without warnings.

### Task 6.3: Closing

- [ ] **Step 1:** `CHANGES.md`: `Xahau`: the namespace and its types, the operators of `XahauAmount`; `Xrpl`: that the engine files are shared and nothing changed. `CLAUDE.md`: `Xahau.Quotes`, the tools, how to classify an amendment, what to do when the pin moves: vectors, records, table, sample. `.ci-config/xahau-release-watch.sh` lists these four steps in its pull request.
- [ ] **Step 2:** Section 10 of the specification, sentence by sentence, with the link to its evidence, in the pull request.
- [ ] **Step 3:** The branch leaves the triggers of task 1.1. **packages**, with an application that references both libraries and uses `Xrpl.Amounts` and `Xahau.Quotes` in one file.
- [ ] **Step 4:** A review of the whole branch by a reader who has not worked on it. Then one pull request into `dev`, after the support of Xahau itself. The owner decides on the merge.

---

# Decisions

Where the specification leaves something open, or is not right. Those marked **S** are corrected in the specification with this plan.

| # | Decision | Reason |
| --- | --- | --- |
| 1 **S** | A quote on the state after one that a hook can refuse has `StateNotExact`, whatever it read | section 6 tied it to XAH and owner count; when the first transaction is refused, everything it did is missing |
| 2 **S** | Number, ticket, `LastLedgerSequence` and fee are checked before `preclaim` | section 7 began with `preclaim`; the node checks these first (`applySteps.cpp:141-176`), so the code would be another |
| 3 **S** | The table of amendments is made from `features.macro` | `source.json` has only the 114 that a node lists. `AMM` and twelve others that the release does not support are not in it, and `AMM` is one that has to be recognized |
| 4 **S** | Debits by layer are a rule for Xahau always, not only with the old arithmetic | the node keeps layers under both |
| 5 **S** | An account with a listening hook that can refuse is in `UncertainAccounts` too | its hook can write state before the engine and, when it asks for it, once more afterwards |
| 6 | The loader runs the engine to learn what is needed | a second version of the rules for paths in the loader would drift; the engine cannot ask for less than it reads |
| 7 | An error of the node ends the load with an exception; only the limits of the caller leave something unknown | section 6 allows both; a program can repeat a load, and a quote with half a market after a lost connection helps nobody |
| 8 | `XahauQuoteNotSuccessfulException` beside `XahauQuoteNotExactException` | "the ledger will refuse this" and "I do not know" need different answers from a program |
| 9 | `IsDeliveredInFull` for payments; `ForLedger` on market and quote | review focus 2 and 4 |
| 10 | `HookCanChangeReserve` is decided by computing the quote with the lowest and the highest owner count that a hook can cause | "decides about the result" cannot be read off; three calculations are cheap and only needed when a hook listens |
| 11 | A `Fee` above the balance is `terINSUF_FEE_B` | the transaction does not get past the open ledger |
| 12 | `AccountTxnId` is not supported in a quote | in a plan it needs the hash of a transaction that is not signed yet |
| 13 | More than 1,000 touched offers: an exception | the node cleans up at most 1,000, and beyond that a transaction can end as `tecOVERSIZE`, which the engine does not compute |
| 14 | The list of `QuoteAsync` for a plan ends at the first unknown quote | nothing can be said about what follows; a loop with `RequireSuccess` throws at the last entry |
| 15 | `QualityOf` is a member of the market | the price depends on the rules and on the tick size of the issuers |
| 16 | `XahauGenesis` and `DeletableAccounts` are followed, not assumed | they only give the first number of a new account, and many of the node's own tests run without the first |
| 17 | The comparison with the published engine has a list of expected differences | the correction before this feature is in no published version yet; the list may hold only its cases |
| 18 | The replay uses the library's own loader | the loader is part of what a user relies on; the metadata stays an independent witness |
