#nullable disable
using System;
using System.Collections.Generic;

namespace Xrpl.Amounts
{
    /// <summary>Where a quote is when something is read: its own checks, <c>preclaim</c>, or what runs after the fee.</summary>
    internal enum DexStage
    {
        Checks,
        Preclaim,
        Apply,
    }

    /// <summary>What a lookup asked for.</summary>
    internal enum DexNeedKind
    {
        Account,
        Line,

        /// <summary>A book of which nothing was read.</summary>
        Book,

        /// <summary>A book read in part, past the part read.</summary>
        EndOfBook,

        /// <summary>An offer a transaction names: the one it cancels.</summary>
        Offer,
    }

    /// <summary>One thing that was asked for and is neither loaded nor proven absent.</summary>
    /// <param name="Kind">What it is.</param>
    /// <param name="First">The address of an account, the first account of a line, or the ledger index of an offer.</param>
    /// <param name="Second">The second account of a line.</param>
    /// <param name="Currency">The currency of a line.</param>
    /// <param name="Book">A book.</param>
    internal sealed record DexNeed(DexNeedKind Kind, string First, string Second, string Currency, DexBook Book);

    /// <summary>One holding the transaction wrote, before and after it. Null: there was no such line, or no such account.</summary>
    internal sealed record FinalBalance(string Account, XrplAmount? Before, XrplAmount? After);

    /// <summary>How many ledger entries a transaction changes, as far as a snapshot can tell.</summary>
    /// <param name="Offers">The offers taken, reduced or removed; a placed one is not counted.</param>
    /// <param name="Accounts">The accounts whose XRP, owner count or sequence it writes.</param>
    /// <param name="LinesChanged">The lines that exist before and after.</param>
    /// <param name="LinesMadeOrDeleted">The lines that exist only before or only after.</param>
    internal sealed record TouchedCount(int Offers, int Accounts, int LinesChanged, int LinesMadeOrDeleted);

    /// <summary>What a recorded evaluation gives besides its result.</summary>
    internal sealed record TracedChanges(IReadOnlyList<FinalBalance> Balances, TouchedCount Count);

    /// <summary>
    /// What a snapshot knows to be absent from the ledger, so that a lookup that finds nothing is told from one that was
    /// never loaded. Immutable. Books are not here: the snapshot says which were read and down to which price
    /// (<see cref="DexSnapshot.ReadBooks"/>, <see cref="DexSnapshot.PartialBooks"/>).
    /// </summary>
    internal sealed class DexKnowledge
    {
        private readonly HashSet<string> _accounts;
        private readonly HashSet<LineKey> _lines;
        private readonly HashSet<string> _offers;

        internal DexKnowledge(
            IEnumerable<string> absentAccounts = null,
            IEnumerable<LineKey> absentLines = null,
            IEnumerable<string> absentOffers = null)
        {
            _accounts = new HashSet<string>(absentAccounts ?? Array.Empty<string>(), StringComparer.Ordinal);
            _lines = new HashSet<LineKey>(absentLines ?? Array.Empty<LineKey>());
            // Ledger indexes are hex, whose case means nothing.
            _offers = new HashSet<string>(absentOffers ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        }

        internal bool IsAbsent(string account) => _accounts.Contains(account);

        internal bool IsAbsent(string account, string peer, string currency) => _lines.Contains(LineKey.Of(account, peer, currency));

        internal bool IsAbsent(LineKey line) => _lines.Contains(line);

        internal bool IsAbsentOffer(string index) => _offers.Contains(index);

        /// <summary>
        /// The knowledge of the snapshot a transaction leaves: what it deleted is proven absent, and what it made is
        /// no longer. This instance when nothing changes.
        /// </summary>
        internal DexKnowledge With(
            IReadOnlyList<LineKey> deletedLines,
            IReadOnlyList<LineKey> madeLines,
            IReadOnlyList<string> removedOffers,
            string madeOffer,
            IEnumerable<string> madeAccounts)
        {
            HashSet<string> accounts = null;
            foreach (string account in madeAccounts)
            {
                if (_accounts.Contains(account))
                    (accounts ??= new HashSet<string>(_accounts, _accounts.Comparer)).Remove(account);
            }

            HashSet<LineKey> lines = null;
            foreach (LineKey line in deletedLines)
            {
                if (!_lines.Contains(line))
                    (lines ??= new HashSet<LineKey>(_lines)).Add(line);
            }

            foreach (LineKey line in madeLines)
            {
                // The set as it is by now: a line may be deleted and made in one step.
                if ((lines ?? _lines).Contains(line))
                    (lines ??= new HashSet<LineKey>(_lines)).Remove(line);
            }

            HashSet<string> offers = null;
            foreach (string index in removedOffers)
            {
                if (!_offers.Contains(index))
                    (offers ??= new HashSet<string>(_offers, _offers.Comparer)).Add(index);
            }

            if (madeOffer != null && (offers ?? _offers).Contains(madeOffer))
                (offers ??= new HashSet<string>(_offers, _offers.Comparer)).Remove(madeOffer);

            return accounts == null && lines == null && offers == null
                ? this
                : new DexKnowledge(accounts ?? _accounts, lines ?? _lines, offers ?? _offers);
        }
    }

    /// <summary>
    /// What a result rested on: what was asked for and not known, and whose XRP or owner count decided something. One
    /// for each quote, made by the caller, so that it is there when a transaction is refused too. Not thread-safe.
    /// </summary>
    internal sealed class DexTrace
    {
        private readonly List<DexNeed> _needs = new List<DexNeed>();
        private readonly HashSet<(DexNeedKind Kind, string First, string Second, string Currency, BookKey Book)> _asked =
            new HashSet<(DexNeedKind Kind, string First, string Second, string Currency, BookKey Book)>();
        private readonly List<(string Account, DexStage Stage)> _nativeReads = new List<(string Account, DexStage Stage)>();
        private readonly HashSet<(string Account, DexStage Stage)> _read = new HashSet<(string Account, DexStage Stage)>();

        internal DexStage Stage { get; set; }

        /// <summary>The code comes from <c>preclaim</c>, on the untouched state: nothing after it ran.</summary>
        internal bool RefusedInPreclaim { get; private set; }

        internal IReadOnlyCollection<DexNeed> Needs => _needs;

        internal IReadOnlyCollection<(string Account, DexStage Stage)> NativeReads => _nativeReads;

        /// <summary>Set by an evaluation, whose <c>preclaim</c> refuses or lets through.</summary>
        internal void Preclaimed(bool refused) => RefusedInPreclaim = refused;

        internal void Need(DexNeed need)
        {
            BookKey book = need.Book == null ? default : BookKey.Of(need.Book.TakerPays, need.Book.TakerGets, need.Book.DomainId);
            if (_asked.Add((need.Kind, need.First, need.Second, need.Currency, book)))
                _needs.Add(need);
        }

        /// <summary>The account's XRP or owner count decided something, at <see cref="Stage"/>.</summary>
        internal void NativeRead(string account)
        {
            if (_read.Add((account, Stage)))
                _nativeReads.Add((account, Stage));
        }

        /// <summary>
        /// A lookup of an account found nothing. The empty address stands for XRP and is no account. Without
        /// knowledge nothing is proven absent, here and for lines and offers.
        /// </summary>
        internal void MissedAccount(DexKnowledge knowledge, string address)
        {
            if (!string.IsNullOrEmpty(address) && knowledge?.IsAbsent(address) != true)
                Need(new DexNeed(DexNeedKind.Account, address, null, null, null));
        }

        /// <summary>A lookup of a trust line found nothing.</summary>
        internal void MissedLine(DexKnowledge knowledge, LineKey line)
        {
            if (knowledge?.IsAbsent(line) != true)
                Need(new DexNeed(DexNeedKind.Line, line.First, line.Second, line.Currency, null));
        }

        /// <summary>A lookup of an offer by its ledger index found nothing.</summary>
        internal void MissedOffer(DexKnowledge knowledge, string index)
        {
            if (knowledge?.IsAbsentOffer(index) != true)
                Need(new DexNeed(DexNeedKind.Offer, index.ToUpperInvariant(), null, null, null));
        }
    }
}
