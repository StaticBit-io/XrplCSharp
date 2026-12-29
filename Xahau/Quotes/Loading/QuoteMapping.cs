using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Quotes.Loading;

/// <summary>A transaction run on a market, and what a quote says of it.</summary>
/// <remarks>
/// A quote has a result only when nothing that the checks, the engine or the hooks asked for is unknown. Every final
/// balance is that of the snapshot the engine leaves; what a sender spends and an owner pays is worked out from such
/// balances, exactly.
/// </remarks>
internal static class QuoteMapping
{
    /// <summary>The most ledger objects that a transaction may change (<c>Protocol.h:54</c>, <c>Transactor.cpp:2399</c>).</summary>
    private const int MostObjects = 5_200;

    // The most bytes of metadata that a ledger takes from one transaction (Serializer.h:146, ApplyStateTable.cpp:334-344,
    // Transactor.cpp:2801-2811); above it the result is tecOVERSIZE as well. The bound on objects does not cover this one:
    // a changed line counts as one object and is several hundred bytes, so that 5,200 objects can be 2 MB. The bytes are
    // bounded on their own, from the fields the node writes into the metadata (ApplyStateTable.cpp:160-300). A list of the
    // entries of a directory is not one of them (sfields.macro, sfIndexes).
    private const int MostBytes = 918_744;

    // A removed offer: 370 for the offer, and for each of its two directories 4 pages (ApplyView.cpp, dirRemove: the page,
    // the one before, the one after, the root), 260 for a page of a book and 180 for a page of an owner.
    private const long RemovedOfferBytes = 370 + 4 * 260 + 4 * 180;

    private const long LineBytes = 500;

    // A line that is made or deleted: itself, the two accounts that are threaded to it, and two owner directories.
    private const long MadeLineBytes = LineBytes + 2 * 80 + 2 * 4 * 180;

    // An account: what the node sends for it as JSON, which is longer than its bytes, and the frame of the node.
    private const long AccountFrameBytes = 150;

    private const long NewAccountBytes = 300;

    // An account whose JSON is not there: every optional field, 256 namespaces of hooks and 32 remarks.
    private const long UnreadAccountBytes = 30_000;

    // Ten hooks of an account that collects, each with its return string.
    private const long CollectorHookBytes = 4_000;

    // The transaction's own: a placed offer and its directories, the delivered amount, the hooks of its two parties.
    private const long OwnBytes = 12_000;

    // An offer or a line that goes, or comes, with up to five pages in each of two directories (ApplyView.cpp, dirRemove).
    private const int ObjectAndPages = 11;

    // The transaction's own: the account of the sender, a placed offer, its directories.
    private const int OfItself = 20;

    private const int Digits = 16;

    private static readonly BigInteger TenToSixteen = BigInteger.Pow(10, Digits);

    /// <summary>An upper bound of the ledger objects that a transaction changes; pages of directories are guessed.</summary>
    internal static long SizeBound(TouchedCount count)
        => (long)ObjectAndPages * (count.Offers + count.LinesMadeOrDeleted) + count.LinesChanged + count.Accounts + OfItself;

    /// <summary>An upper bound of the bytes of the metadata.</summary>
    /// <param name="count">What the transaction changes.</param>
    /// <param name="read">The bytes of what differs from one object to the next: accounts, and notes.</param>
    internal static long ByteBound(TouchedCount count, long read)
        => RemovedOfferBytes * count.Offers + MadeLineBytes * count.LinesMadeOrDeleted + LineBytes * count.LinesChanged
            + OwnBytes + read;

    /// <summary>Whether the node might answer <c>tecOVERSIZE</c> for the length of the metadata.</summary>
    internal static bool HasTooManyBytes(long bytes) => bytes > MostBytes;

    /// <summary>Whether the node might answer <c>tecOVERSIZE</c> for the number of objects.</summary>
    internal static bool IsTooLarge(TouchedCount count) => SizeBound(count) > MostObjects;

    internal static XahauOfferQuote Offer(XahauMarket market, OfferCreate offer)
    {
        MarketState state = market.State;
        LedgerRules rules = state.Context.Rules.Rules;
        EngineCurrency currency = new();
        OfferCreateCrossing.Order order = EngineOrders.Of(offer, 0, currency);
        order.OfferIdIsForeign = offer.OfferId is { } id && state.IsForeignOffer(id);

        Outcome outcome = Evaluate(state, offer, destination: null, trace =>
        {
            OfferCrossingResult result = OfferCreateCrossing.Run(state.Snapshot, order, rules, trace);
            return new Ran(result.EngineResult, result.FailedCheck, result.Applied, result.SnapshotAfter, result.Touched,
                result.Offers, result.Fills, result.NeedsDeeperBooks, result.Paid, result.Received,
                result.PlacedTakerPays, result.PlacedTakerGets, result.FinalBalances);
        });

        // Before it looks at the reserve the node has removed what it found unfunded on the way, which the result of the
        // engine does not show (CreateOffer.cpp:844-851, 1235-1249): every offer that was loaded counts.
        QuoteValues values = Values(market, offer, outcome, currency, out Changes? changes,
            code => code == "tecINSUF_RESERVE_OFFER" && AreTooManyToRemove(state));
        if (values.EngineResult != "tesSUCCESS")
        {
            return new XahauOfferQuote(
                offer, WithLoadedPart(values, outcome, ran => OfferAmounts(state, order, ran, new Changes(state, ran.After), currency)));
        }

        string sender = order.Account;
        Ran ran = outcome.Ran;
        XrplAmount pays = order.TakerPays;
        XrplAmount gets = order.TakerGets;

        (Exact spent, Exact received) = OfferSides(order, ran, changes!);

        XahauPlacedOffer? placed = null;
        Exact forecast = spent;
        if (ran.PlacedPays is { } placedPays && ran.PlacedGets is { } placedGets)
        {
            string index = LedgerIds.Offer(sender, offer.TicketSequence ?? offer.Sequence!.Value);
            XrplQuality quality = DexIndex.Of(ran.After).Offers[index].Quality;
            placed = new XahauPlacedOffer(
                index, currency.Out(placedPays), currency.Out(placedGets),
                new XahauQuality(quality.Value, Issue(offer.TakerPays), Issue(offer.TakerGets)));

            uint rate = TransferRate(ran.After, gets.Asset, sender);
            Exact rest = Exact.Of(placedGets);
            if (rate != OfferCrossing.QualityOne)
                rest = new Exact(rest.Units * rate, rest.Exponent - 9);
            forecast = spent.Plus(rest);
        }

        return new XahauOfferQuote(
            offer,
            values with
            {
                Spent = Amount(currency, gets.Asset, spent, up: false),
                Received = Amount(currency, pays.Asset, received, up: false),
            },
            Amount(currency, gets.Asset, forecast, up: true),
            placed,
            IsFilled(state, order, ran, rules));
    }

    internal static XahauPaymentQuote Payment(XahauMarket market, Payment payment)
    {
        MarketState state = market.State;
        LedgerRules rules = state.Context.Rules.Rules;
        EngineCurrency currency = new();
        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 0, currency);

        Outcome outcome = Evaluate(state, payment, order.Destination, trace =>
        {
            PaymentFlowResult result = PaymentFlow.Run(state.Snapshot, order, rules, trace);
            return new Ran(result.EngineResult, result.FailedCheck, result.Applied, result.SnapshotAfter, result.Touched,
                result.Offers, result.Fills, result.NeedsDeeperBooks, result.Paid, result.DeliveredAmount,
                null, null, result.FinalBalances, result.DeliveredAmount);
        });

        QuoteValues values = Values(market, payment, outcome, currency, out Changes? changes,
            code => code == "tecPATH_PARTIAL" && payment.DeliverMin is not null && IsTooLargeWithoutMinimum(state, payment));
        if (values.EngineResult != "tesSUCCESS")
        {
            return new XahauPaymentQuote(
                payment, WithLoadedPart(values, outcome, ran => PaymentAmounts(order, ran, new Changes(state, ran.After), currency)));
        }

        Ran ran = outcome.Ran;
        (XahauAmount spentAmount, XahauAmount receivedAmount) = PaymentAmounts(order, ran, changes!, currency);
        return new XahauPaymentQuote(
            payment,
            values with { Spent = spentAmount, Received = receivedAmount },
            !(ran.Delivered!.Value < order.Amount));
    }

    // What the sender of an offer spends and receives, exactly.
    private static (Exact Spent, Exact Received) OfferSides(OfferCreateCrossing.Order order, Ran ran, Changes changes)
    {
        string sender = order.Account;
        XrplAmount pays = order.TakerPays;
        XrplAmount gets = order.TakerGets;

        // Where one of the two is the sender's own token and both have the same code, a line of the sender can carry
        // both, and its balance shows the difference alone.
        bool isOneLine = pays.Kind != AmountKind.Xrp && gets.Kind != AmountKind.Xrp && pays.Asset.Currency == gets.Asset.Currency
            && (pays.Asset.Issuer == sender || gets.Asset.Issuer == sender);
        // With an offer of the sender's own taken, the balances show what was exchanged less what came back.
        bool isExchange = isOneLine || TakesOwnOffers(ran, sender);
        Exact spent = isExchange
            ? Exact.Of(ran.Paid!.Value)
            : changes.Left(sender, gets.Asset, anyIssuer: gets.Asset.Issuer == sender, order.Fee);
        Exact received = isExchange
            ? Exact.Of(ran.Got!.Value)
            : changes.Arrived(sender, pays.Asset, anyIssuer: pays.Asset.Issuer == sender, order.Fee);
        return (spent, received);
    }

    private static (XahauAmount Spent, XahauAmount Received) OfferAmounts(
        MarketState state, OfferCreateCrossing.Order order, Ran ran, Changes changes, EngineCurrency currency)
    {
        (Exact spent, Exact received) = OfferSides(order, ran, changes);
        return (
            Amount(currency, order.TakerGets.Asset, spent, up: false),
            Amount(currency, order.TakerPays.Asset, received, up: false));
    }

    private static (XahauAmount Spent, XahauAmount Received) PaymentAmounts(
        PaymentFlow.PaymentOrder order, Ran ran, Changes changes, EngineCurrency currency)
    {
        string sender = order.Account;
        XrplAmount source = order.SendMax ?? order.Amount;

        // Without a SendMax, or with one in the sender's own name, any of the sender's tokens of the code pays.
        bool anyIssuer = order.SendMax is null || source.Asset.Issuer == sender;

        // Paid to oneself with the code that pays, the balances show what left less what came back.
        bool isOneAsset = order.Destination == sender && source.Kind != AmountKind.Xrp && order.Amount.Kind != AmountKind.Xrp
            && source.Asset.Currency == order.Amount.Asset.Currency
            && (anyIssuer || source.Asset.Issuer == order.Amount.Asset.Issuer || order.Amount.Asset.Issuer == sender);
        Exact spent = isOneAsset || TakesOwnOffers(ran, sender)
            ? Exact.Of(ran.Paid!.Value)
            : changes.Left(sender, source.Asset, anyIssuer, order.Fee);
        return (Amount(currency, source.Asset, spent, up: false), currency.Out(ran.Delivered!.Value));
    }

    // What the run on the loaded part gives, to be shown and never acted on. Null without a run, and where the checks
    // before the engine could not be made.
    private static QuoteValues WithLoadedPart(
        QuoteValues values, Outcome outcome, Func<Ran, (XahauAmount Spent, XahauAmount Received)> amounts)
    {
        if (values.EngineResult is not null || outcome.IsNotChecked || outcome.Ran is not { } ran)
            return values;

        string code;
        try
        {
            code = EngineCodes.Of(ran.Code, ran.Check);
        }
        catch (XahauQuoteUnsupportedException)
        {
            return values;
        }

        if (code != "tesSUCCESS")
            return values with { LoadedPart = new XahauLoadedPart(code, null, null) };
        (XahauAmount spent, XahauAmount received) = amounts(ran);
        return values with { LoadedPart = new XahauLoadedPart(code, spent, received) };
    }

    /// <summary>See <see cref="XahauMarket.QualityOf"/>.</summary>
    internal static XahauQuality Quality(MarketState state, OfferCreate offer)
    {
        LedgerRules rules = state.Context.Rules.Rules;
        EngineCurrency currency = new();
        OfferCreateCrossing.Order order = EngineOrders.Of(offer, 0, currency);
        foreach (XrplAmount side in new[] { order.TakerPays, order.TakerGets })
        {
            if (side.Kind != AmountKind.Xrp && state.Account(side.Asset.Issuer) is null
                && !state.Snapshot.Knowledge.IsAbsent(side.Asset.Issuer))
            {
                throw new InvalidOperationException("An issuer of this offer was not loaded, and with it its tick size.");
            }
        }

        const string NoPrice = "This offer has no price: the tick size rounds a side of it to nothing, or the sides are too far apart.";
        ulong quality;
        try
        {
            if (Rounded(state, order, rules) is not { } rounded)
                throw new InvalidOperationException(NoPrice);
            quality = XrplQuality.FromAmounts(rounded.Pays, rounded.Gets, rules).Value;
        }
        catch (ArithmeticException error)
        {
            // Sides too far apart have a rate of zero, which the tick size divides by.
            throw new InvalidOperationException(NoPrice, error);
        }
        return quality != 0
            ? new XahauQuality(quality, Issue(offer.TakerPays), Issue(offer.TakerGets))
            : throw new InvalidOperationException(NoPrice);
    }

    /// <summary>See <see cref="XahauMarket.LargestTakerGets"/>.</summary>
    internal static XahauAmount LargestTakerGets(MarketState state, XahauAmount total)
    {
        if (total.IsNegative)
            throw new ArgumentException("A total is not negative.", nameof(total));
        if (total.IsNative)
            return total;

        string issuer = total.Issuer!;
        DexAccount? account = state.Account(issuer);
        if (account is null && !state.Snapshot.Knowledge.IsAbsent(issuer))
        {
            throw new InvalidOperationException(
                "The issuer of this token was not loaded, and with it its transfer rate.");
        }

        uint rate = account is null || account.TransferRate == 0 ? OfferCrossing.QualityOne : account.TransferRate;
        Exact given = Exact.Parse(total.Value);

        // total / (rate / 10^9) * (1 - 10^-12), cut: every part that is taken rounds up what the owner is debited.
        const int Precision = 40;
        BigInteger units = given.Units * (BigInteger.Pow(10, 12) - 1) * BigInteger.Pow(10, Precision) / rate;
        Exact largest = new(units, given.Exponent - 3 - Precision);

        IssuedCurrency asset = new() { Currency = LedgerText.CurrencyBytes(total.Currency), Issuer = issuer };
        return XahauAmount.ReadToken(total.Currency, issuer, Token(asset, largest, up: false).ToString());
    }

    // ----- running -----

    private sealed record Ran(
        string Code, LedgerCheck Check, bool Applied, DexSnapshot After, TouchedCount Touched,
        IReadOnlyList<OfferChange> Offers, IReadOnlyList<OfferFill> Fills, bool Deeper, XrplAmount? Paid, XrplAmount? Got,
        XrplAmount? PlacedPays, XrplAmount? PlacedGets, IReadOnlyList<FinalBalance> Written, XrplAmount? Delivered = null);

    /// <summary>
    /// One of three: a code with which a check refuses the transaction; what was missing; or what the engine did.
    /// </summary>
    private sealed record Outcome(
        string? Refusal, IReadOnlyList<MarketNeed> Missing, bool IsNotLoaded, Ran Ran, DexTrace Trace,
        bool IsNotChecked = false)
    {
        /// <summary>Whether the node gets to the hooks: what a check, preclaim or preflight refuses never does.</summary>
        public bool HooksRun => Refusal is null && Trace.Stage == DexStage.Apply && !Trace.RefusedInPreclaim;
    }

    private static Outcome Evaluate(
        MarketState state, XahauTransaction transaction, string? destination, Func<DexTrace, Ran> run)
    {
        DexTrace trace = new() { Stage = DexStage.Checks };
        List<MarketNeed> needs = new();
        string? refusal = TransactionChecks.Refusal(transaction, state, trace, needs);

        // preflight, which the node runs first, is what the rules of the wallet have done already.
        if (refusal is not null)
            return new Outcome(refusal, [], false, null!, trace);

        // A check that could not be made leaves the later ones unmade too.
        bool isNotChecked = needs.Count > 0;

        Ran? ran = null;
        Exception? failure = null;
        try
        {
            ran = run(trace);
        }
        catch (Exception error) when (error
            is KeyNotFoundException or ArgumentException or InvalidOperationException or ArithmeticException
            or FlowFailedException)
        {
            // The engine reached something that is not there, or could not write the state that follows. A fault of the
            // library's rules is not caught.
            failure = error;
        }

        needs.AddRange(trace.Needs.Select(MarketNeed.From));
        // Hooks run once preclaim has passed, whatever the engine then says.
        if (trace.Stage == DexStage.Apply && !trace.RefusedInPreclaim)
            Unloaded(state, transaction, destination, ran, needs);

        bool isNotLoaded = needs.Count > 0 || ran is { Deeper: true };
        if (!isNotLoaded && failure is not null)
        {
            throw new XahauQuoteUnsupportedException(
                $"This cannot be quoted: the library cannot carry the transaction out on this state ({failure.Message})",
                inner: failure);
        }
        return new Outcome(null, needs, isNotLoaded, ran!, trace, isNotChecked);
    }

    // What the engine takes for absent without asking: preauthorizations, and the hooks of those who have a say or are
    // charged for one.
    private static void Unloaded(
        MarketState state, XahauTransaction transaction, string? destination, Ran? ran, List<MarketNeed> needs)
    {
        string sender = EngineOrders.Classic(transaction.Account).Address;
        Hooks(state, sender, needs);
        if (destination is not null && destination != sender)
        {
            Hooks(state, destination, needs);
            if (state.Account(destination) is { DepositAuth: true })
                Ask(state, MarketNeed.DepositPreauth(destination, sender), needs);
        }

        if (ran is { Applied: true })
            Collectors(state, ran.After, needs, ran.Written);
    }

    // An account that collects has its hooks run when a line of it changes, its own or one of its token.
    internal static void Collectors(
        MarketState state, DexSnapshot after, List<MarketNeed> needs, IReadOnlyList<FinalBalance>? written = null)
    {
        foreach (string account in WrittenLineAccounts(state, after, written ?? []))
        {
            // Unknown is not the same as one that collects nothing.
            Ask(state, MarketNeed.Account(account), needs);
            if (Collects(state, account))
                Hooks(state, account, needs);
        }
    }

    private static bool Collects(MarketState state, string account)
        => state.Find<AccountRootEntry>(MarketNeed.Account(account)).Value?.EntryFlags is { } flags
            && flags.HasFlag(AccountRootFlags.TshCollect);

    private static void Ask(MarketState state, MarketNeed need, List<MarketNeed> needs)
    {
        if (!state.IsKnown(need))
            needs.Add(need);
    }

    private static void Hooks(MarketState state, string account, List<MarketNeed> needs)
    {
        MarketNeed hook = MarketNeed.Hook(account);
        Ask(state, hook, needs);
        if (!state.IsKnown(hook))
            return;
        foreach (InstalledHook installed in state.Find<HookEntry>(hook).Value?.Hooks ?? [])
        {
            if (installed.HookHash is { } hash)
                Ask(state, MarketNeed.HookDefinition(hash), needs);
        }
    }

    /// <summary>
    /// The accounts at either end of the lines that the transaction writes and leaves: those it makes or changes, also a
    /// line that ends as it began, which the node writes all the same. A deleted line gives none: the node looks for it
    /// in the view that no longer has it (<c>Transactor.cpp:2739-2742</c>, <c>ApplyStateTable.cpp:437-438</c>,
    /// <c>ApplyViewBase.cpp:201-204</c>).
    /// </summary>
    internal static IEnumerable<string> WrittenLineAccounts(
        MarketState state, DexSnapshot after, IReadOnlyList<FinalBalance> written)
        => Changes.Lines(state, after)
            .Where(line => line.After is not null)
            .SelectMany(line => new[] { line.Key.First, line.Key.Second })
            .Concat(written
                .Where(balance => balance.After is { Asset.Issuer: not null })
                .SelectMany(balance => new[] { balance.Account, balance.After!.Value.Asset.Issuer }))
            .Distinct(StringComparer.Ordinal);

    // ----- too large for a ledger -----

    private static bool IsTooLargeAfter(MarketState state, DexSnapshot after, TouchedCount count, IReadOnlyList<OfferChange> offers)
        => IsTooLarge(count) || HasTooManyBytes(ByteBound(count, BytesRead(state, after, offers)));

    // What is not the same for every object: accounts, the hooks of those that collect, and notes.
    private static long BytesRead(MarketState state, DexSnapshot after, IReadOnlyList<OfferChange> offers)
    {
        long bytes = 0;
        HashSet<string> parties = new(StringComparer.Ordinal);
        foreach (DexAccount account in Changes.Accounts(state, after))
        {
            parties.Add(account.Address);
            AccountRootEntry? root = state.Find<AccountRootEntry>(MarketNeed.Account(account.Address)).Value;
            bytes += root is null
                ? NewAccountBytes
                : AccountFrameBytes + (root.Raw?.GetRawText().Length ?? UnreadAccountBytes);
        }

        foreach (LineChange line in Changes.Lines(state, after))
        {
            parties.Add(line.Key.First);
            parties.Add(line.Key.Second);
            MarketNeed need = MarketNeed.Line(line.Key.First, line.Key.Second, line.Key.Currency);
            bytes += LoadedOffer.SizeOf(state.Find<RippleStateEntry>(need).Value?.Remarks);
        }

        HashSet<string> changed = offers.Select(offer => offer.Index).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bytes += RemarksOfOffers(state).Where(offer => changed.Contains(offer.Id)).Sum(offer => offer.Bytes);
        return bytes + CollectorHookBytes * parties.Count(account => Collects(state, account));
    }

    // The notes of the offers that were read, from the books and from those named to be cancelled.
    private static IEnumerable<(string Id, long Bytes)> RemarksOfOffers(MarketState state)
        => state.Books.Values.SelectMany(book => book.Part.Offers)
            .Select(offer => (offer.Id, Bytes: offer.RemarkBytes))
            .Concat(state.Entries
                .Where(pair => pair.Value is OfferEntry)
                .Select(pair => (Id: pair.Key.Key, Bytes: LoadedOffer.SizeOf(((OfferEntry)pair.Value!).Remarks))))
            .DistinctBy(offer => offer.Id, StringComparer.OrdinalIgnoreCase);

    // Every offer that was loaded removed: more than a run can have removed of what there is.
    private static bool AreTooManyToRemove(MarketState state)
    {
        int offers = state.Snapshot.Offers.Count;
        return (long)ObjectAndPages * offers + OfItself > MostObjects
            || HasTooManyBytes(RemovedOfferBytes * offers + OwnBytes + RemarksOfOffers(state).Sum(offer => offer.Bytes));
    }

    // Less than DeliverMin arrived: the node had made the whole run by then, and counts what it changed
    // (Payment.cpp:447-457, Transactor.cpp:2399). The engine says tecPATH_PARTIAL without it, so it is run again.
    private static bool IsTooLargeWithoutMinimum(MarketState state, Payment payment)
    {
        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment with { DeliverMin = null }, 0, new EngineCurrency());
        PaymentFlowResult run = PaymentFlow.Run(
            state.Snapshot, order, state.Context.Rules.Rules, new DexTrace { Stage = DexStage.Checks });
        return run.EngineResult switch
        {
            "tesSUCCESS" => IsTooLargeAfter(state, run.SnapshotAfter, run.Touched, run.Offers),
            // A check of the node after the run failed: what the run changed is not in the result.
            "tecINTERNAL" => true,
            _ => false,
        };
    }

    // ----- what a quote says -----

    private static QuoteValues Values(
        XahauMarket market, XahauTransaction transaction, Outcome outcome, EngineCurrency currency, out Changes? changes,
        Func<string, bool> isFailureTooLarge)
    {
        MarketState state = market.State;
        QuoteValues values = new()
        {
            ForLedger = market.ForLedger,
            RestsOn = market.Applied,
            AcceptedAmendments = state.Context.Rules.Accepted,
        };
        changes = null;

        if (outcome.Refusal is { } refusal)
            return Untaken(refusal);
        if (outcome.IsNotLoaded)
            return values with { Reservations = [NotEnoughLoaded(outcome.Missing)], Missing = outcome.Missing };

        Ran ran = outcome.Ran;
        string code = EngineCodes.Of(ran.Code, ran.Check);
        if (!ran.Applied)
            return Untaken(code);

        // The node counts what a run changed before it takes back what a tec takes back. Where the result of the engine
        // does not have all of that, the caller says how much it can have been. What preclaim refuses ran nothing.
        bool isTooLarge = IsTooLargeAfter(state, ran.After, ran.Touched, ran.Offers)
            || (!outcome.Trace.RefusedInPreclaim && isFailureTooLarge(code));
        if (isTooLarge)
        {
            throw new XahauQuoteUnsupportedException(
                $"This cannot be quoted: the transaction may change more than a ledger takes from one, {MostObjects} objects "
                + $"or {MostBytes} bytes of metadata.");
        }

        changes = new Changes(state, ran.After);
        MarketNeed? ticket = transaction.TicketSequence is { } number
            ? MarketNeed.Ticket(EngineOrders.Classic(transaction.Account).Address, number)
            : null;
        (IReadOnlyList<XahauReservation> reservations, PlanDoubt doubt) =
            Reservations.Of(
                state, transaction, outcome.HooksRun, outcome.Trace, WrittenLineAccounts(state, ran.After, ran.Written),
                market.Doubt);
        return values with
        {
            EngineResult = code,
            Offers = QuotedOffers(state, ran, currency),
            Accounts = changes.QuotedAccounts(),
            Lines = changes.QuotedLines(currency),
            Reservations = reservations,
            UncertainAccounts = doubt.Uncertain,
            After = market.Follow(transaction, state.Followed(ran.After, ticket), doubt),
        };

        // What no ledger takes leaves the market as it is, but for what a hook can make of it: one that refuses turns
        // a tem of the engine into tecHOOK_REJECTED, which is applied.
        QuoteValues Untaken(string result)
        {
            (IReadOnlyList<XahauReservation> found, PlanDoubt after) =
                Reservations.Of(state, transaction, outcome.HooksRun, outcome.Trace, [], market.Doubt);
            return values with
            {
                EngineResult = result,
                Reservations = found,
                UncertainAccounts = after.Uncertain,
                After = market.Doubting(after),
            };
        }
    }

    private static XahauReservation NotEnoughLoaded(IReadOnlyList<MarketNeed> missing)
    {
        IEnumerable<string> Accounts(MarketNeed need) => need.Kind switch
        {
            MarketNeedKind.Account or MarketNeedKind.Hook => [need.Key],
            MarketNeedKind.Line => need.Parts().Take(2),
            MarketNeedKind.Ticket => need.Parts().Take(1),
            MarketNeedKind.DepositPreauth => need.Parts(),
            _ => [],
        };
        string kinds = string.Join(", ", missing.Select(need => need.Kind).Distinct().Order());
        return new XahauReservation(
            XahauReservationKind.NotEnoughLoaded,
            missing.SelectMany(Accounts).Distinct().Order(StringComparer.Ordinal).ToList(),
            "Not everything that the transaction needs was loaded"
                + (kinds.Length > 0 ? $": {kinds}." : ": a book was read past what there is of it."));
    }

    private static bool TakesOwnOffers(Ran ran, string sender)
        => ran.Fills.Any(fill => !fill.IsPool && fill.Owner == sender);

    // What an owner paid and received is the difference of what the offer says before and after, as the metadata
    // show it. It is not the sum of what was taken, which the arithmetic of the ledger makes a different number.
    private static List<XahauQuotedOffer> QuotedOffers(MarketState state, Ran ran, EngineCurrency currency)
    {
        LedgerRules rules = state.Context.Rules.Rules;
        IReadOnlyDictionary<string, DexOffer> before = DexIndex.Of(state.Snapshot).Offers;
        ILookup<string, OfferFill> fills = ran.Fills.Where(fill => !fill.IsPool)
            .ToLookup(fill => fill.OfferIndex, StringComparer.OrdinalIgnoreCase);
        List<XahauQuotedOffer> offers = new();
        foreach (OfferChange change in ran.Offers.OrderBy(one => one.Index, StringComparer.Ordinal))
        {
            DexOffer old = before[change.Index];
            XrplAmount pays;
            XrplAmount gets;
            if (change.Deleted)
            {
                // What it says when it leaves: each part taken off in turn, as the node writes the offer.
                pays = old.TakerPays;
                gets = old.TakerGets;
                foreach (OfferFill fill in fills[change.Index])
                {
                    pays = XrplAmountMath.Subtract(pays, fill.In.WithAsset(pays.Asset), rules);
                    gets = XrplAmountMath.Subtract(gets, fill.Out.WithAsset(gets.Asset), rules);
                }
            }
            else
            {
                pays = change.TakerPays!.Value;
                gets = change.TakerGets!.Value;
            }

            offers.Add(new XahauQuotedOffer(
                change.Index,
                change.Account,
                Change(change.Reason),
                change.Deleted ? null : currency.Out(pays),
                change.Deleted ? null : currency.Out(gets),
                Amount(currency, old.TakerPays.Asset, Exact.Of(old.TakerPays).Minus(Exact.Of(pays)), up: false),
                Amount(currency, old.TakerGets.Asset, Exact.Of(old.TakerGets).Minus(Exact.Of(gets)), up: false)));
        }
        return offers;
    }

    private static XahauOfferChange Change(OfferRemovalReason? reason) => reason switch
    {
        null => XahauOfferChange.TakenInPart,
        OfferRemovalReason.Consumed => XahauOfferChange.Taken,
        OfferRemovalReason.Unfunded => XahauOfferChange.Unfunded,
        OfferRemovalReason.Expired => XahauOfferChange.Expired,
        OfferRemovalReason.Empty => XahauOfferChange.Empty,
        OfferRemovalReason.DeepFrozen => XahauOfferChange.DeepFrozen,
        OfferRemovalReason.TooSmall => XahauOfferChange.TooSmall,
        OfferRemovalReason.Unauthorized => XahauOfferChange.Unauthorized,
        OfferRemovalReason.SelfCrossed => XahauOfferChange.SelfCrossed,
        OfferRemovalReason.Cancelled => XahauOfferChange.Cancelled,
        // Xahau has neither permissioned domains nor multi-purpose tokens.
        _ => throw new InvalidOperationException($"The engine removed an offer for a reason that Xahau does not have: {reason}."),
    };

    // Whether the offer is left with nothing to place for the reason that it was served in full
    // (CreateOffer.cpp: flowCross, what is left of the amounts).
    private static bool IsFilled(
        MarketState state, OfferCreateCrossing.Order order, Ran ran, LedgerRules rules)
    {
        if (Rounded(state, order, rules) is not { } rounded)
            return false;

        if (!order.Flags.HasFlag(OfferOrderFlags.Sell))
            return IsNothing(XrplAmountMath.Subtract(rounded.Pays, ran.Got!.Value.WithAsset(rounded.Pays.Asset), rules));

        XrplAmount given = ran.Paid!.Value.WithAsset(rounded.Gets.Asset);
        uint rate = TransferRate(state.Snapshot, rounded.Gets.Asset, order.Account);
        if (rate != OfferCrossing.QualityOne)
            given = XrplAmountMath.DivRound(given, StepMath.RateAmount(rate), given.Asset, roundUp: true, rules);
        return IsNothing(XrplAmountMath.Subtract(rounded.Gets, given, rules));

        static bool IsNothing(XrplAmount left) => left.IsZero || left.IsNegative;
    }

    // The offer's amounts with the tick size of its issuers (CreateOffer.cpp:1064-1105); null when a side is rounded
    // to nothing.
    private static (XrplAmount Pays, XrplAmount Gets)? Rounded(
        MarketState state, OfferCreateCrossing.Order order, LedgerRules rules)
    {
        int tickSize = 16;
        foreach (XrplAmount side in new[] { order.TakerPays, order.TakerGets })
        {
            if (side.Kind != AmountKind.Xrp && state.Account(side.Asset.Issuer) is { TickSize: > 0 } issuer)
                tickSize = Math.Min(tickSize, issuer.TickSize);
        }

        return OfferCreateCrossing.RoundToTickSize(
            order.TakerPays, order.TakerGets, tickSize, order.Flags.HasFlag(OfferOrderFlags.Sell), rules);
    }

    private static uint TransferRate(DexSnapshot snapshot, IssuedCurrency asset, string sender)
    {
        if (asset.Issuer is null || asset.Issuer == sender)
            return OfferCrossing.QualityOne;
        return DexIndex.Of(snapshot).Accounts.TryGetValue(asset.Issuer, out DexAccount? issuer) && issuer.TransferRate != 0
            ? issuer.TransferRate
            : OfferCrossing.QualityOne;
    }

    private static XahauIssue Issue(XahauAmount amount)
        => amount.IsNative ? XahauIssue.Native : XahauIssue.Read(amount.Currency, amount.Issuer);

    // ----- exact numbers -----

    /// <summary>A number with no bound of its digits: <c>Units</c> times ten to the <c>Exponent</c>.</summary>
    private readonly record struct Exact(BigInteger Units, int Exponent)
    {
        internal static Exact Of(XrplAmount amount)
        {
            BigInteger units = amount.StMantissa;
            return units.IsZero ? default : new Exact(amount.IsNegative ? -units : units, amount.StExponent);
        }

        // A value as XahauAmount has it: a sign, digits with or without a point, and an exponent.
        internal static Exact Parse(string value)
        {
            int at = value.IndexOfAny(['e', 'E']);
            int exponent = at < 0 ? 0 : int.Parse(value.AsSpan(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            string digits = at < 0 ? value : value[..at];
            int point = digits.IndexOf('.');
            if (point >= 0)
            {
                exponent -= digits.Length - point - 1;
                digits = digits.Remove(point, 1);
            }
            return new Exact(
                BigInteger.Parse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), exponent);
        }

        internal Exact Plus(Exact other)
        {
            if (Units.IsZero)
                return other;
            if (other.Units.IsZero)
                return this;
            int exponent = Math.Min(Exponent, other.Exponent);
            return new Exact(
                Units * BigInteger.Pow(10, Exponent - exponent) + other.Units * BigInteger.Pow(10, other.Exponent - exponent),
                exponent);
        }

        internal Exact Minus(Exact other) => Plus(new Exact(-other.Units, other.Exponent));
    }

    // A token has 16 digits: cut toward zero, or rounded away from it where the number is a cost that is forecast.
    private static XrplAmount Token(IssuedCurrency asset, Exact number, bool up)
    {
        BigInteger units = BigInteger.Abs(number.Units);
        int exponent = number.Exponent;
        bool isCut = false;
        while (units >= TenToSixteen)
        {
            isCut |= !(units % 10).IsZero;
            units /= 10;
            exponent++;
        }
        if (up && isCut && ++units == TenToSixteen)
        {
            units /= 10;
            exponent++;
        }
        while (!units.IsZero && units < TenToSixteen / 10)
        {
            units *= 10;
            exponent--;
        }

        // Below the smallest amount of the ledger there is nothing.
        if (units.IsZero || exponent < XrplAmount.MinIouExponent)
            return XrplAmount.Zero(asset);
        string sign = number.Units.Sign < 0 ? "-" : string.Empty;
        return XrplAmount.Parse(asset, string.Create(CultureInfo.InvariantCulture, $"{sign}{units}e{exponent}"));
    }

    private static XahauAmount Amount(EngineCurrency currency, IssuedCurrency asset, Exact number, bool up)
    {
        if (asset.Issuer is not null)
            return currency.Out(Token(asset, number, up));

        // Drops are whole, and XAH has no transfer rate that would leave a part of one.
        return XahauAmount.Native((long)(number.Units * BigInteger.Pow(10, number.Exponent)));
    }

    // ----- what changed between two snapshots -----

    private readonly record struct LineChange(LineKey Key, DexTrustLine? Before, DexTrustLine? After);

    private sealed class Changes
    {
        private readonly MarketState _state;
        private readonly DexSnapshot _after;
        private readonly List<LineChange> _lines;

        internal Changes(MarketState state, DexSnapshot after)
        {
            _state = state;
            _after = after;
            _lines = Lines(state, after).ToList();
        }

        internal static IEnumerable<LineChange> Lines(MarketState state, DexSnapshot after)
        {
            HashSet<LineKey> kept = new();
            foreach (DexTrustLine line in after.TrustLines)
            {
                LineKey key = LineKey.Of(line.Account, line.Balance.Asset.Issuer, line.Balance.Asset.Currency);
                kept.Add(key);
                DexTrustLine? before = state.Line(key);
                if (before is null || (!ReferenceEquals(before, line) && Differ(before, line)))
                    yield return new LineChange(key, before, line);
            }

            foreach (DexTrustLine line in state.Snapshot.TrustLines)
            {
                LineKey key = LineKey.Of(line.Account, line.Balance.Asset.Issuer, line.Balance.Asset.Currency);
                if (!kept.Contains(key))
                    yield return new LineChange(key, line, null);
            }
        }

        /// <summary>The accounts whose XAH, owner count or number differ, and those that are new.</summary>
        internal static IEnumerable<DexAccount> Accounts(MarketState state, DexSnapshot after)
        {
            foreach (DexAccount account in after.Accounts)
            {
                DexAccount? before = state.Account(account.Address);
                if (before is null || (!ReferenceEquals(before, account) && (before.Balance != account.Balance
                    || before.OwnerCount != account.OwnerCount || before.Sequence != account.Sequence)))
                {
                    yield return account;
                }
            }
        }

        // What an offer or a payment can write on a line.
        private static bool Differ(DexTrustLine before, DexTrustLine after)
            => Held(before, before.Account) != Held(after, before.Account) || before.Reserve != after.Reserve
                || before.PeerReserve != after.PeerReserve || before.NoRipple != after.NoRipple
                || before.PeerNoRipple != after.PeerNoRipple;

        private static XrplAmount Held(DexTrustLine line, string account)
            => line.Account == account ? line.Balance : -line.Balance;

        internal List<XahauQuotedAccount> QuotedAccounts()
        {
            List<XahauQuotedAccount> accounts = new();
            foreach (DexAccount account in Accounts(_state, _after).OrderBy(one => one.Address, StringComparer.Ordinal))
            {
                DexAccount? before = _state.Account(account.Address);
                accounts.Add(new XahauQuotedAccount(
                    account.Address,
                    before is null,
                    XahauAmount.Native(checked((long)(before?.Balance ?? 0))),
                    XahauAmount.Native(checked((long)account.Balance)),
                    account.OwnerCount,
                    account.Sequence));
            }
            return accounts;
        }

        internal List<XahauQuotedLine> QuotedLines(EngineCurrency currency)
        {
            List<(string Low, string High, string Code, XahauQuotedLine Line)> lines = new();
            foreach (LineChange change in _lines)
            {
                // The low account of the ledger object is the one with the smaller id, not the smaller address.
                bool isFirstLow = XrplCodec.DecodeAccountID(change.Key.First).AsSpan()
                    .SequenceCompareTo(XrplCodec.DecodeAccountID(change.Key.Second)) < 0;
                string low = isFirstLow ? change.Key.First : change.Key.Second;
                string high = isFirstLow ? change.Key.Second : change.Key.First;
                IssuedCurrency asset = new() { Currency = change.Key.Currency, Issuer = high };
                XahauAmount? Balance(DexTrustLine? line)
                    => line is null ? null : currency.Out(Held(line, low).WithAsset(asset));

                XahauAmount? before = Balance(change.Before);
                XahauAmount? after = Balance(change.After);
                string code = (after ?? before)!.Currency;
                lines.Add((low, high, change.Key.Currency, new XahauQuotedLine(low, high, code, before, after)));
            }

            return lines
                .OrderBy(line => line.Low, StringComparer.Ordinal)
                .ThenBy(line => line.High, StringComparer.Ordinal)
                .ThenBy(line => line.Code, StringComparer.Ordinal)
                .Select(line => line.Line)
                .ToList();
        }

        /// <summary>What left the sender in this asset, the fee apart.</summary>
        internal Exact Left(string sender, IssuedCurrency asset, bool anyIssuer, ulong fee)
            => asset.Issuer is null
                ? Native(sender).Minus(new Exact(fee, 0))
                : Tokens(sender, asset, anyIssuer);

        /// <summary>What the sender received in this asset, the fee apart.</summary>
        internal Exact Arrived(string sender, IssuedCurrency asset, bool anyIssuer, ulong fee)
        {
            Exact left = asset.Issuer is null ? Native(sender).Minus(new Exact(fee, 0)) : Tokens(sender, asset, anyIssuer);
            return new Exact(-left.Units, left.Exponent);
        }

        // Its XAH before less its XAH after.
        private Exact Native(string sender)
            => new Exact(_state.Account(sender)!.Balance, 0)
                .Minus(new Exact(DexIndex.Of(_after).Accounts[sender].Balance, 0));

        // The sum over the sender's lines of the code, of what it held before less what it holds after: its line to the
        // issuer, or all of them where the token is its own or any of them pays.
        private Exact Tokens(string sender, IssuedCurrency asset, bool anyIssuer)
        {
            Exact sum = default;
            foreach (LineChange change in _lines)
            {
                bool isFirst = change.Key.First == sender;
                string peer = isFirst ? change.Key.Second : change.Key.First;
                if ((!isFirst && change.Key.Second != sender) || change.Key.Currency != asset.Currency
                    || (!anyIssuer && peer != asset.Issuer))
                {
                    continue;
                }

                if (change.Before is { } before)
                    sum = sum.Plus(Exact.Of(Held(before, sender)));
                if (change.After is { } after)
                    sum = sum.Minus(Exact.Of(Held(after, sender)));
            }
            return sum;
        }
    }
}
