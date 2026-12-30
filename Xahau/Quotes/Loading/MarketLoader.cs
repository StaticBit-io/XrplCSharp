using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.Amounts;

using static Xrpl.Models.Common.Common;

namespace Xahau.Quotes.Loading;

/// <summary>Loads what offers and payments can touch, all of one ledger.</summary>
/// <remarks>
/// First what the transactions name, then what the engine asks for: each transaction is run on what there is, the
/// recorder says what was missing, and that is loaded. The loader has no rules of its own about paths.
/// </remarks>
internal static class MarketLoader
{
    /// <summary>How often the engine is run for more; what is missing after that is unknown.</summary>
    internal const int MaxRounds = 20;

    /// <summary>Loads what the transactions can touch.</summary>
    /// <param name="reader">The ledger.</param>
    /// <param name="transactions">Offers and payments that the wallet would sign, in the order of the plan.</param>
    /// <param name="options">The limits and the accepted amendments.</param>
    /// <param name="token">Ends the call early.</param>
    /// <param name="maxRounds">How often the engine is run for more; fewer than <see cref="MaxRounds"/> only in tests.</param>
    /// <param name="areAlternatives">See <see cref="MarketContext.AreAlternatives"/>.</param>
    internal static async Task<MarketState> LoadAsync(
        ILedgerReader reader,
        IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions options,
        CancellationToken token,
        int maxRounds = MaxRounds,
        bool areAlternatives = false)
    {
        AmendmentsEntry? amendments;
        FeeSettingsEntry? fees;
        try
        {
            using CancellationTokenSource failed = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<AmendmentsEntry?> first = Cancelling(
                reader.EntryAsync<AmendmentsEntry>(XahauLedgerEntrySelector.Index(LedgerIds.Amendments()), failed.Token), failed);
            Task<FeeSettingsEntry?> second = Cancelling(
                reader.EntryAsync<FeeSettingsEntry>(XahauLedgerEntrySelector.Index(LedgerIds.FeeSettings()), failed.Token), failed);
            await Task.WhenAll(first, second).ConfigureAwait(false);
            amendments = await first.ConfigureAwait(false);
            fees = await second.ConfigureAwait(false);
        }
        catch (RequestLimitException)
        {
            throw new XahauMarketLoadException(
                $"{nameof(XahauMarketOptions.MaxRequests)} does not reach to the amendments and fees of the ledger, "
                + "without which there is no market.");
        }

        // Before anything else is read: under other rules there is nothing to load.
        EngineRules rules = EngineRules.From(
            amendments?.Amendments?.ToList() ?? new List<string>(), options.AcceptedAmendments);
        (ulong reserveBase, ulong reserveIncrement) = Reserves(fees);

        MarketContext context = new(
            reader.Ledger,
            MarketRules(amendments),
            rules,
            reserveBase,
            reserveIncrement,
            transactions.ToList().AsReadOnly())
        {
            AreAlternatives = areAlternatives,
        };
        Work work = new(reader, context, options.BookDepth);
        await work.LoadAsync(Named(transactions), token).ConfigureAwait(false);
        await work.RunAsync(maxRounds, token).ConfigureAwait(false);
        return work.State();
    }

    /// <summary>Loads more of the same ledger: what is asked for here, and what the engine then asks for.</summary>
    /// <param name="reader">The reader that <paramref name="state"/> was loaded with, whose requests are counted on.</param>
    /// <param name="state">What there is.</param>
    /// <param name="needs">What a quote was missing.</param>
    /// <param name="depth">How many offers of a book are read now.</param>
    /// <param name="token">Ends the call early.</param>
    internal static async Task<MarketState> DeepenAsync(
        ILedgerReader reader,
        MarketState state,
        IReadOnlyCollection<MarketNeed> needs,
        int depth,
        CancellationToken token)
    {
        if (reader.Ledger.Hash != state.Context.Ledger.Hash)
            throw new ArgumentException("The reader is of another ledger than the state.", nameof(reader));

        Work work = new(reader, state.Context, depth);
        work.Take(state);
        await work.LoadAsync(needs, token).ConfigureAwait(false);
        await work.RunAsync(MaxRounds, token).ConfigureAwait(false);
        return work.State();
    }

    private static async Task<T> Cancelling<T>(Task<T> task, CancellationTokenSource others)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not RequestLimitException)
        {
            await others.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    // The node takes either form (Ledger.cpp:660-706). The old one stays in a ledger until a vote on fees writes the
    // object anew, so it can be there with XRPFees enabled.
    private static (ulong Base, ulong Increment) Reserves(FeeSettingsEntry? fees)
    {
        if (fees?.ReserveBaseDrops is { } reserveBase && fees.ReserveIncrementDrops is { } reserveIncrement)
            return (Drops(reserveBase), Drops(reserveIncrement));
        if (fees is { ReserveBaseDrops: null, ReserveIncrementDrops: null, ReserveBase: { } old, ReserveIncrement: { } oldIncrement })
            return (old, oldIncrement);
        throw new XahauMarketLoadException("The ledger has no fee settings with both reserves.", "ledger_entry");
    }

    private static ulong Drops(XahauAmount amount)
        => amount.TryGetDrops(out long drops) && drops >= 0
            ? (ulong)drops
            : throw new XahauMarketLoadException("A reserve of the ledger is no amount of XAH.", "ledger_entry");

    private static XahauMarketRules MarketRules(AmendmentsEntry? amendments)
    {
        static XahauMarketAmendment Of(string id, DateTimeOffset? since)
        {
            AmendmentEntry? entry = AmendmentClasses.Find(id);
            return new XahauMarketAmendment(
                id.ToUpperInvariant(),
                entry?.Name,
                entry is { Supported: true, Class: not AmendmentClass.Unsupported },
                since);
        }

        return new XahauMarketRules(
            (amendments?.Amendments ?? Array.Empty<string>()).Select(id => Of(id, null)),
            (amendments?.Majorities ?? Array.Empty<Majority>())
                .Select(majority => Of(majority.Amendment!, LedgerTime.Read(majority.CloseTime))));
    }

    // Step 3: what the transactions name. The books of an offer are here; those of a payment are what the engine asks.
    private static IEnumerable<MarketNeed> Named(IReadOnlyList<XahauTransaction> transactions)
    {
        List<MarketNeed> needs = new();
        foreach (XahauTransaction transaction in transactions)
        {
            string sender = EngineOrders.Classic(transaction.Account).Address;
            needs.Add(MarketNeed.Account(sender));
            if (transaction.TicketSequence is { } ticket)
                needs.Add(MarketNeed.Ticket(sender, ticket));
            needs.Add(MarketNeed.Hook(sender));

            switch (transaction)
            {
                case OfferCreate offer:
                    XahauIssue pays = Issue(offer.TakerPays);
                    XahauIssue gets = Issue(offer.TakerGets);
                    AddIssuers(needs, pays, gets);
                    if (offer.OfferSequence is { } sequence)
                        needs.Add(MarketNeed.OfferToCancel(LedgerIds.Offer(sender, sequence)));
                    if (offer.OfferId is { } id)
                        needs.Add(MarketNeed.OfferToCancel(id));

                    // Crossed are the offers that ask for what this one gives.
                    needs.Add(MarketNeed.Book(gets, pays));
                    if (!pays.IsNative && !gets.IsNative)
                    {
                        needs.Add(MarketNeed.Book(gets, XahauIssue.Native));
                        needs.Add(MarketNeed.Book(XahauIssue.Native, pays));
                    }
                    break;
                case Payment payment:
                    string destination = EngineOrders.Classic(payment.Destination).Address;
                    needs.Add(MarketNeed.Account(destination));
                    needs.Add(MarketNeed.Hook(destination));
                    foreach (XahauAmount? amount in new[] { payment.Amount, payment.SendMax, payment.DeliverMin })
                    {
                        if (amount is not null)
                            AddIssuers(needs, Issue(amount));
                    }
                    break;
            }
        }

        return needs;
    }

    private static void AddIssuers(List<MarketNeed> needs, params XahauIssue[] assets)
        => needs.AddRange(assets.Where(asset => !asset.IsNative).Select(asset => MarketNeed.Account(asset.Issuer!)));

    private static XahauIssue Issue(XahauAmount amount)
        => amount.IsNative ? XahauIssue.Native : XahauIssue.Read(amount.Currency, amount.Issuer);

    /// <summary>One load: what is known so far, and how it grows.</summary>
    private sealed class Work
    {
        private readonly ILedgerReader _reader;
        private readonly MarketContext _context;
        private readonly int _depth;
        private readonly Dictionary<MarketNeed, XahauLedgerEntry?> _entries = new();
        private readonly Dictionary<MarketNeed, LoadedBook> _books = new();

        // Asked for and not had. Asking again in this load would give the same.
        private readonly HashSet<MarketNeed> _failed = new();

        // What an earlier load of this market did not get. It may be asked for again, and stays unknown until it is had.
        private readonly List<MarketNeed> _missed = new();

        // The senders of the payments to each destination, whose preauthorization it may ask for.
        private readonly ILookup<string, string> _payers;

        internal Work(ILedgerReader reader, MarketContext context, int depth)
        {
            _reader = reader;
            _context = context;
            _depth = depth;
            _payers = context.Transactions.OfType<Payment>()
                .Select(payment => (
                    Sender: EngineOrders.Classic(payment.Account).Address,
                    Destination: EngineOrders.Classic(payment.Destination).Address))
                .Where(pair => pair.Sender != pair.Destination)
                .Distinct()
                .ToLookup(pair => pair.Destination, pair => pair.Sender, StringComparer.Ordinal);
        }

        internal void Take(MarketState state)
        {
            foreach ((MarketNeed need, XahauLedgerEntry? entry) in state.Entries)
                _entries.Add(need, entry);
            foreach ((MarketNeed need, LoadedBook book) in state.Books)
                _books.Add(need, book);
            _missed.AddRange(state.Unknown);
        }

        internal MarketState State()
        {
            MarketState Of(IReadOnlyCollection<MarketNeed> unknown) => new(_context, _entries, _books, unknown);
            return Of(_failed.Union(_missed)
                .Where(need => !_entries.ContainsKey(need) && !_books.ContainsKey(need))
                .ToList());
        }

        /// <summary>Runs the engine and loads what it was missing, until it misses nothing that can be had.</summary>
        internal async Task RunAsync(int rounds, CancellationToken token)
        {
            for (int round = 0; round < rounds; round++)
            {
                token.ThrowIfCancellationRequested();
                MarketState state = State();
                List<MarketNeed> needs = Missing(state).Where(Wants).Distinct().ToList();
                if (needs.Count == 0)
                    return;
                await LoadAsync(needs, token).ConfigureAwait(false);
            }

            // What the last round added may ask for more, which stays unknown.
            foreach (MarketNeed need in Missing(State()).Where(Wants))
                _failed.Add(Key(need));
        }

        /// <summary>Loads the needs, and then what each object that came says is needed too.</summary>
        internal async Task LoadAsync(IEnumerable<MarketNeed> needs, CancellationToken token)
        {
            List<MarketNeed> wave = needs.Select(Key).Where(Wants).Distinct().ToList();
            while (wave.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                using CancellationTokenSource failed = CancellationTokenSource.CreateLinkedTokenSource(token);
                Answer[] answers = await Task.WhenAll(wave.Select(need => Cancelling(FetchAsync(need, failed.Token), failed)))
                    .ConfigureAwait(false);

                List<MarketNeed> next = new();
                for (int i = 0; i < wave.Count; i++)
                    Store(wave[i], answers[i], next);
                wave = next.Where(Wants).Distinct().ToList();
            }
        }

        private static MarketNeed Key(MarketNeed need)
            => need.Kind == MarketNeedKind.EndOfBook ? need with { Kind = MarketNeedKind.Book } : need;

        private bool Wants(MarketNeed need)
        {
            MarketNeed key = Key(need);
            if (_failed.Contains(key))
                return false;
            if (key.Kind != MarketNeedKind.Book)
                return !_entries.ContainsKey(key);
            return !_books.TryGetValue(key, out LoadedBook? book) || (!book.Part.IsWhole && book.Depth < _depth);
        }

        private readonly record struct Answer(bool IsKnown, XahauLedgerEntry? Entry = null, BookPart? Book = null);

        private async Task<Answer> FetchAsync(MarketNeed need, CancellationToken token)
        {
            try
            {
                switch (need.Kind)
                {
                    case MarketNeedKind.Book:
                        (XahauIssue pays, XahauIssue gets) = need.Assets();
                        BookPart? known = _books.GetValueOrDefault(need)?.Part;
                        return new Answer(
                            true, Book: await _reader.BookAsync(pays, gets, _depth, known, token).ConfigureAwait(false));
                    case MarketNeedKind.Account:
                        return await EntryAsync<AccountRootEntry>(LedgerIds.AccountRoot(need.Key), token).ConfigureAwait(false);
                    case MarketNeedKind.Line:
                        string[] line = need.Parts();
                        // No trust line has one account at both ends, and there is no id for one.
                        return line[0] == line[1]
                            ? new Answer(true)
                            : await EntryAsync<RippleStateEntry>(LedgerIds.RippleState(line[0], line[1], line[2]), token)
                                .ConfigureAwait(false);
                    case MarketNeedKind.Ticket:
                        string[] ticket = need.Parts();
                        uint number = uint.Parse(ticket[1], System.Globalization.CultureInfo.InvariantCulture);
                        return await EntryAsync<TicketEntry>(LedgerIds.Ticket(ticket[0], number), token).ConfigureAwait(false);
                    case MarketNeedKind.OfferToCancel:
                        return await EntryAsync<XahauLedgerEntry>(need.Key, token).ConfigureAwait(false);
                    case MarketNeedKind.DepositPreauth:
                        string[] preauth = need.Parts();
                        return await EntryAsync<DepositPreauthEntry>(LedgerIds.DepositPreauth(preauth[0], preauth[1]), token)
                            .ConfigureAwait(false);
                    case MarketNeedKind.Hook:
                        return await EntryAsync<HookEntry>(LedgerIds.Hook(need.Key), token).ConfigureAwait(false);
                    case MarketNeedKind.HookDefinition:
                        return await EntryAsync<HookDefinitionEntry>(LedgerIds.HookDefinition(need.Key), token)
                            .ConfigureAwait(false);
                    default:
                        throw new ArgumentOutOfRangeException(nameof(need), need.Kind, "No such thing is loaded.");
                }
            }
            catch (RequestLimitException)
            {
                return new Answer(false);
            }
        }

        private async Task<Answer> EntryAsync<T>(string index, CancellationToken token)
            where T : XahauLedgerEntry
            => new Answer(true, await _reader.EntryAsync<T>(XahauLedgerEntrySelector.Index(index), token).ConfigureAwait(false));

        private void Store(MarketNeed need, Answer answer, List<MarketNeed> next)
        {
            if (!answer.IsKnown)
            {
                _failed.Add(need);
                return;
            }

            if (need.Kind == MarketNeedKind.Book)
            {
                Store(need, answer.Book!, next);
                return;
            }

            // An object that cannot be taken for what it should be is unknown, never absent.
            if (answer.Entry is RippleStateEntry unreadable && !CanRead(unreadable))
            {
                _failed.Add(need);
                return;
            }

            Require(need, answer.Entry);
            _entries[need] = answer.Entry;
            switch (answer.Entry)
            {
                case AccountRootEntry account:
                    AccountRootFlags flags = account.EntryFlags ?? AccountRootFlags.None;
                    if (flags.HasFlag(AccountRootFlags.TshCollect))
                        next.Add(MarketNeed.Hook(need.Key));
                    if (flags.HasFlag(AccountRootFlags.DepositAuth))
                        next.AddRange(_payers[need.Key].Select(sender => MarketNeed.DepositPreauth(need.Key, sender)));
                    break;
                case HookEntry hook:
                    next.AddRange((hook.Hooks ?? Array.Empty<InstalledHook>())
                        .Where(installed => installed.HookHash is not null)
                        .Select(installed => MarketNeed.HookDefinition(installed.HookHash!)));
                    break;
            }
        }

        // Step 4: the owners of the offers, what they give and what they are given.
        private void Store(MarketNeed need, BookPart part, List<MarketNeed> next)
        {
            // A book that is read again for more may come out shorter when the requests run out: the longer start
            // of the same ledger's book stays.
            if (_books.TryGetValue(need, out LoadedBook? before) && !part.IsWhole && part.Offers.Count < before.Part.Offers.Count)
                part = before.Part;

            // Nothing was read of a book that has offers: it is as unknown as before.
            if (!part.IsWhole && part.Offers.Count == 0)
            {
                _failed.Add(need);
                return;
            }

            _books[need] = new LoadedBook(part, _depth);
            (XahauIssue pays, XahauIssue gets) = need.Assets();
            foreach (XahauIssue asset in new[] { gets, pays })
            {
                if (!asset.IsNative)
                    next.Add(MarketNeed.Account(asset.Issuer!));
            }

            foreach (LoadedOffer offer in part.Offers)
            {
                next.Add(MarketNeed.Account(offer.Owner));
                foreach (XahauIssue asset in new[] { gets, pays })
                {
                    if (!asset.IsNative && asset.Issuer != offer.Owner)
                        next.Add(MarketNeed.Line(offer.Owner, asset.Issuer!, asset.Currency));
                }
            }
        }

        // What a lock holds back has to be read, or the line would be taken for more free than it is.
        private static bool CanRead(RippleStateEntry line)
        {
            if (line.LockedBalance is not { } locked)
                return (line.LockCount ?? 0) == 0;
            return !locked.IsNative && line.Balance is { IsNative: false } balance
                && LedgerText.CurrencyBytes(locked.Currency) == LedgerText.CurrencyBytes(balance.Currency);
        }

        // The id says which object it is; what the object says of itself has to agree.
        private static void Require(MarketNeed need, XahauLedgerEntry? entry)
        {
            bool agrees = (need.Kind, entry) switch
            {
                (_, null) => true,
                (MarketNeedKind.Account, AccountRootEntry root) => root.Account == need.Key
                    && root.Sequence is not null && root.Balance is { IsNative: true, IsNegative: false }
                    // Required of every account: missing, they would read as no settings and nothing owned.
                    && root.Flags is not null && root.OwnerCount is not null,
                (MarketNeedKind.Line, RippleStateEntry line) => line.Flags is not null && IsLine(need.Parts(), line),
                (MarketNeedKind.Hook, HookEntry hook) => hook.Hooks is not null,
                (MarketNeedKind.Ticket, TicketEntry ticket) => ticket.Account == need.Parts()[0]
                    && ticket.TicketSequence?.ToString(System.Globalization.CultureInfo.InvariantCulture) == need.Parts()[1],
                (MarketNeedKind.DepositPreauth, DepositPreauthEntry preauth)
                    => preauth.Account == need.Parts()[0] && preauth.Authorize == need.Parts()[1],
                (MarketNeedKind.OfferToCancel, OfferEntry offer) => offer is
                { Account: not null, TakerPays: not null, TakerGets: not null, BookDirectory.Length: 64 },
                _ => true,
            };
            if (!agrees)
                throw new XahauMarketLoadException($"The object for {need.Kind} {need.Key} is not that one.", "ledger_entry");
        }

        // The signs of the balance and of the lock go by which account is the low one: the one with the smaller id.
        private static bool IsLine(string[] parts, RippleStateEntry line)
            => line is
            {
                Balance.IsNative: false,
                LowLimit: { IsNative: false, Issuer: { } low } lowLimit,
                HighLimit: { IsNative: false, Issuer: { } high } highLimit,
            }
                && ((low == parts[0] && high == parts[1]) || (low == parts[1] && high == parts[0]))
                && XrplCodec.DecodeAccountID(low).AsSpan().SequenceCompareTo(XrplCodec.DecodeAccountID(high)) < 0
                && LedgerText.CurrencyBytes(line.Balance.Currency) == parts[2]
                && LedgerText.CurrencyBytes(lowLimit.Currency) == parts[2]
                && LedgerText.CurrencyBytes(highLimit.Currency) == parts[2];

        // Step 5: the engine, on each transaction in turn.
        private List<MarketNeed> Missing(MarketState state)
        {
            List<MarketNeed> needs = new();
            DexSnapshot snapshot = state.Snapshot;
            EngineCurrency currency = new();
            foreach (XahauTransaction transaction in _context.Transactions)
            {
                DexTrace trace = new();
                try
                {
                    DexSnapshot after = Run(state, snapshot, transaction, currency, trace);
                    if (!_context.AreAlternatives)
                        snapshot = after;
                }
                catch (Exception error) when (error
                    is KeyNotFoundException or ArgumentException or InvalidOperationException or ArithmeticException
                    or FlowFailedException)
                {
                    // The engine reached something that is not there, or could not write the state that follows, as
                    // for a number that a loaded offer has already. What it asked for is recorded, and the quote, which
                    // runs the same engine, has its own say. A fault of the library's rules is not caught.
                }

                needs.AddRange(trace.Needs.Select(MarketNeed.From));
            }

            return needs;
        }

        // The state the transaction leaves; the one given when it cannot be run, as without its sender.
        private DexSnapshot Run(
            MarketState state, DexSnapshot snapshot, XahauTransaction transaction, EngineCurrency currency, DexTrace trace)
        {
            string sender = EngineOrders.Classic(transaction.Account).Address;
            if (snapshot.Accounts.FirstOrDefault(account => account.Address == sender) is not { } account)
                return snapshot;

            switch (transaction)
            {
                case OfferCreate offer:
                    OfferCreateCrossing.Order order = EngineOrders.Of(offer, account.Sequence, currency);
                    order.OfferIdIsForeign = offer.OfferId is { } id && state.IsForeignOffer(id);
                    return OfferCreateCrossing.Run(snapshot, order, _context.Rules.Rules, trace).SnapshotAfter;
                case Payment payment:
                    return PaymentFlow.Run(
                        snapshot, EngineOrders.Of(payment, account.Sequence, currency), _context.Rules.Rules, trace).SnapshotAfter;
                default:
                    return snapshot;
            }
        }
    }
}
