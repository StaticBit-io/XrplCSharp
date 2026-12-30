#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xrpl.Amounts
{
    /// <summary>
    /// Who holds what: an account and an asset, XRP keyed by an empty issuer, an MPT by its
    /// issuance ID in <see cref="Currency"/> and its issuer.
    /// </summary>
    internal readonly record struct HoldingKey(string Account, string Currency, string Issuer, bool IsMpt = false)
    {
        internal static HoldingKey Of(string account, IssuedCurrency asset) =>
            XrplAmount.KindOf(asset) switch
            {
                AmountKind.Xrp => new HoldingKey(account, "XRP", string.Empty),
                AmountKind.Mpt => OfMpt(account, asset.MptIssuanceId),
                _ => new HoldingKey(account, asset.Currency, asset.Issuer),
            };

        internal static HoldingKey OfMpt(string account, string mptIssuanceId) =>
            new HoldingKey(account, DexAssets.MptKey(mptIssuanceId), DexAssets.MptIssuer(mptIssuanceId), true);

        /// <summary>The asset held.</summary>
        internal IssuedCurrency Asset =>
            IsMpt ? DexAssets.Mpt(Currency)
            : Issuer.Length == 0 ? new IssuedCurrency { Currency = "XRP" }
            : new IssuedCurrency { Currency = Currency, Issuer = Issuer };
    }

    /// <summary>
    /// The order books a snapshot covers, keyed by the asset taken in, the asset given out and
    /// the permissioned domain - empty for the open book.
    /// </summary>
    internal readonly record struct BookKey(string InCurrency, string InIssuer, string OutCurrency, string OutIssuer, string Domain)
    {
        internal static BookKey Of(IssuedCurrency @in, IssuedCurrency @out, string domain = null)
        {
            HoldingKey i = HoldingKey.Of(string.Empty, @in);
            HoldingKey o = HoldingKey.Of(string.Empty, @out);
            return new BookKey(i.Currency, i.Issuer, o.Currency, o.Issuer, DomainKey(domain));
        }

        /// <summary>A domain id as book keys compare it: upper-case hex, empty for the open book.</summary>
        internal static string DomainKey(string domain) =>
            string.IsNullOrEmpty(domain) ? string.Empty : domain.ToUpperInvariant();
    }

    /// <summary>A trust line's identity: its two accounts in ordinal order and the currency.</summary>
    internal readonly record struct LineKey(string First, string Second, string Currency)
    {
        internal static LineKey Of(string a, string b, string currency) =>
            string.CompareOrdinal(a, b) <= 0 ? new LineKey(a, b, currency) : new LineKey(b, a, currency);

        internal bool IsFirst(string account) => string.Equals(First, account, StringComparison.Ordinal);

        internal string PeerOf(string account) => IsFirst(account) ? Second : First;
    }

    /// <summary>One account's settings on a trust line.</summary>
    internal sealed record LineSide
    {
        internal static readonly LineSide Default = new LineSide();

        /// <summary>How much of the peer's currency this account trusts it for; null for zero.</summary>
        internal XrplAmount? Limit { get; init; }

        internal uint QualityIn { get; init; }

        internal uint QualityOut { get; init; }

        internal bool NoRipple { get; init; }

        /// <summary>Whether this account froze the line.</summary>
        internal bool Freeze { get; init; }

        /// <summary>Whether this account authorized the peer to hold its currency.</summary>
        internal bool Auth { get; init; }

        /// <summary>Whether the line counts toward this account's owner count.</summary>
        internal bool Reserve { get; init; }

        /// <summary>
        /// Whether this side holds nothing but defaults, so the line may stop counting toward the
        /// account's reserve once its balance is gone: no limit, no qualities, no freeze, and
        /// NoRipple as the account's <c>DefaultRipple</c> implies.
        /// </summary>
        internal bool AtDefaults(bool defaultRipple) =>
            NoRipple != defaultRipple && !Freeze && (Limit == null || Limit.Value.IsZero) && QualityIn == 0 && QualityOut == 0;
    }

    /// <summary>A trust line's fixed settings, as the snapshot gives them.</summary>
    internal sealed class LineInfo
    {
        internal LineKey Key { get; init; }

        internal LineSide First { get; init; } = LineSide.Default;

        internal LineSide Second { get; init; } = LineSide.Default;

        internal bool DeepFrozen { get; init; }

        /// <summary>The balance from the first account's side, the second as the issuer.</summary>
        internal XrplAmount Balance { get; init; }

        internal LineSide Side(string account) => Key.IsFirst(account) ? First : Second;
    }

    /// <summary>
    /// A snapshot indexed for the engine. It never changes once built, so one index serves every
    /// evaluation against the same snapshot instance, concurrent ones included: what a transaction
    /// changes lives in its <see cref="DexView"/> layers and its <see cref="DexWorld"/>.
    /// </summary>
    internal sealed class DexIndex
    {
        // Keyed by instance and held weakly: an index lives as long as its snapshot, and a caller
        // rolling a snapshot forward builds a new instance, which gets an index of its own.
        private static readonly ConditionalWeakTable<DexSnapshot, DexIndex> Cache = new ConditionalWeakTable<DexSnapshot, DexIndex>();

        private readonly Dictionary<string, DexAccount> _accounts;
        private readonly Dictionary<LineKey, LineInfo> _lines;
        private readonly Dictionary<BookKey, List<DexOffer>> _books;
        private readonly Dictionary<string, DexOffer> _offers;
        private readonly List<DexAmmPool> _pools;
        private readonly HashSet<string> _poolAccounts;
        private readonly Dictionary<string, DexMptIssuance> _mptIssuances;
        private readonly Dictionary<(string Account, string Id), DexMptHolding> _mptHoldings;
        private readonly Dictionary<string, DexDomain> _domains;
        private readonly Dictionary<(string Subject, string Issuer, string Type), DexCredential> _credentials;
        private readonly Dictionary<string, DexCredential> _credentialsById;
        // Each partly read book with the price it was read down to; a null price: nothing of it was read.
        private readonly Dictionary<BookKey, DexBook> _partialBooks;

        // The books read, whole or in part; null when the snapshot does not say.
        private readonly HashSet<BookKey> _readBooks;

        /// <summary>The index of <paramref name="snapshot"/>, built on its first use and shared after.</summary>
        /// <exception cref="ArgumentException">The snapshot lists a trust line or an MPT holding twice, or a hybrid offer names no domain.</exception>
        internal static DexIndex Of(DexSnapshot snapshot) =>
            Cache.GetValue(snapshot ?? throw new ArgumentNullException(nameof(snapshot)), static s => new DexIndex(s));

        /// <summary>Makes <paramref name="index"/> the one <see cref="Of"/> returns for <paramref name="snapshot"/>.</summary>
        internal static void Register(DexSnapshot snapshot, DexIndex index) => Cache.AddOrUpdate(snapshot, index);

        /// <summary>Indexes <paramref name="snapshot"/> afresh, bypassing the cache.</summary>
        internal DexIndex(DexSnapshot snapshot)
        {
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            _accounts = new Dictionary<string, DexAccount>(StringComparer.Ordinal);
            _lines = new Dictionary<LineKey, LineInfo>();
            _books = new Dictionary<BookKey, List<DexOffer>>();
            // Ledger indexes are hex, whose case means nothing: an OfferSequence finds its offer however the snapshot spells it.
            _offers = new Dictionary<string, DexOffer>(StringComparer.OrdinalIgnoreCase);
            _pools = new List<DexAmmPool>();
            _poolAccounts = new HashSet<string>(StringComparer.Ordinal);
            _mptIssuances = new Dictionary<string, DexMptIssuance>(StringComparer.Ordinal);
            _mptHoldings = new Dictionary<(string Account, string Id), DexMptHolding>();
            _domains = new Dictionary<string, DexDomain>(StringComparer.Ordinal);
            _credentials = new Dictionary<(string Subject, string Issuer, string Type), DexCredential>();
            _credentialsById = new Dictionary<string, DexCredential>(StringComparer.OrdinalIgnoreCase);
            _partialBooks = new Dictionary<BookKey, DexBook>();

            foreach (DexAccount account in snapshot.Accounts ?? Array.Empty<DexAccount>())
            {
                if (account?.Address != null)
                    _accounts[account.Address] = account;
            }

            foreach (DexTrustLine line in snapshot.TrustLines ?? Array.Empty<DexTrustLine>())
            {
                if (line?.Account != null)
                    AddLine(line);
            }

            foreach (DexMptIssuance issuance in snapshot.MptIssuances ?? Array.Empty<DexMptIssuance>())
            {
                if (issuance?.MptIssuanceId != null)
                    _mptIssuances[DexAssets.MptKey(issuance.MptIssuanceId)] = issuance;
            }

            foreach (DexMptHolding holding in snapshot.MptHoldings ?? Array.Empty<DexMptHolding>())
            {
                if (holding?.Account != null && holding.MptIssuanceId != null)
                    AddMptHolding(holding);
            }

            foreach (DexOffer offer in snapshot.Offers ?? Array.Empty<DexOffer>())
            {
                if (offer == null)
                    continue;

                if (offer.Hybrid && string.IsNullOrEmpty(offer.DomainId))
                    throw new ArgumentException($"The hybrid offer {offer.Index} names no domain.");

                foreach (BookKey book in BooksOf(offer))
                {
                    if (!_books.TryGetValue(book, out List<DexOffer> list))
                        _books[book] = list = new List<DexOffer>();

                    list.Add(offer);
                }

                _offers[offer.Index] = offer;
            }

            // Directories in quality order, better first; within one, the order of the snapshot.
            foreach (List<DexOffer> list in _books.Values)
                StableSortByQuality(list);

            foreach (DexAmmPool pool in snapshot.Pools ?? Array.Empty<DexAmmPool>())
            {
                if (pool?.Account == null)
                    continue;
                AmmOfferMath.RequireTradingFee(pool.TradingFee, nameof(snapshot));
                AmmOfferMath.RequireTradingFee(pool.DiscountedFee, nameof(snapshot));

                _pools.Add(pool);
                _poolAccounts.Add(pool.Account);
                AddPoolHoldings(pool);
            }

            foreach (DexDomain domain in snapshot.Domains ?? Array.Empty<DexDomain>())
            {
                if (domain?.DomainId != null)
                    _domains[BookKey.DomainKey(domain.DomainId)] = domain;
            }

            foreach (DexCredential credential in snapshot.Credentials ?? Array.Empty<DexCredential>())
            {
                if (credential?.Subject == null || credential.Issuer == null || credential.CredentialType == null)
                    continue;

                (string Subject, string Issuer, string Type) key = CredentialKey(credential.Subject, credential.Issuer, credential.CredentialType);
                _credentials[key] = credential;
                _credentialsById[DexIds.Credential(credential.Subject, credential.Issuer, key.Type)] = credential;
            }

            foreach (DexBook book in snapshot.PartialBooks ?? Array.Empty<DexBook>())
            {
                if (book?.TakerPays != null && book.TakerGets != null)
                {
                    BookKey key = BookKey.Of(book.TakerPays, book.TakerGets, book.DomainId);
                    _partialBooks[key] = book.WorstReadQuality != null ? book : ReadDownTo(book, WorstRead(key));
                }
            }

            // A snapshot that says what it knows takes no book for read that it does not list.
            if (snapshot.ReadBooks != null || snapshot.Knowledge != null)
            {
                _readBooks = new HashSet<BookKey>();
                foreach (DexBook book in snapshot.ReadBooks ?? Array.Empty<DexBook>())
                    _readBooks.Add(BookKey.Of(book.TakerPays, book.TakerGets, book.DomainId));

                foreach (DexOffer offer in _offers.Values)
                {
                    if (offer.EnteredLater)
                        AddUnreadBooks(_partialBooks, offer);
                }
            }
        }

        /// <summary>
        /// The index of <paramref name="snapshot"/>, which is <paramref name="parent"/>'s snapshot
        /// with <paramref name="delta"/> written into it: what the delta leaves alone is shared
        /// with the parent, and the result is what indexing the snapshot afresh would give.
        /// </summary>
        internal DexIndex(DexIndex parent, DexSnapshot snapshot, DexIndexDelta delta)
        {
            Snapshot = snapshot;

            _accounts = parent._accounts;
            if (delta.Accounts.Count > 0)
            {
                _accounts = new Dictionary<string, DexAccount>(parent._accounts, parent._accounts.Comparer);
                foreach (DexAccount account in delta.Accounts.Values)
                    _accounts[account.Address] = account;
            }

            _pools = parent._pools;
            if (delta.Pools.Count > 0)
            {
                _pools = new List<DexAmmPool>(parent._pools.Count);
                foreach (DexAmmPool pool in parent._pools)
                    _pools.Add(delta.Pools.TryGetValue(pool.Account, out DexAmmPool changed) ? changed : pool);
            }

            _lines = parent._lines;
            if (delta.Lines.Count > 0 || delta.Pools.Count > 0)
            {
                _lines = new Dictionary<LineKey, LineInfo>(parent._lines, parent._lines.Comparer);
                foreach (KeyValuePair<LineKey, DexTrustLine> change in delta.Lines)
                {
                    _lines.Remove(change.Key);
                    if (change.Value != null)
                        AddLine(change.Value);
                }
            }

            _mptIssuances = parent._mptIssuances;
            if (delta.MptIssuances.Count > 0)
            {
                _mptIssuances = new Dictionary<string, DexMptIssuance>(parent._mptIssuances, parent._mptIssuances.Comparer);
                foreach (KeyValuePair<string, DexMptIssuance> change in delta.MptIssuances)
                    _mptIssuances[change.Key] = change.Value;
            }

            _mptHoldings = parent._mptHoldings;
            if (delta.MptHoldings.Count > 0 || delta.Pools.Count > 0)
            {
                _mptHoldings = new Dictionary<(string Account, string Id), DexMptHolding>(parent._mptHoldings, parent._mptHoldings.Comparer);
                foreach (KeyValuePair<(string Account, string Id), DexMptHolding> change in delta.MptHoldings)
                {
                    _mptHoldings.Remove(change.Key);
                    if (change.Value != null)
                        AddMptHolding(change.Value);
                }
            }

            // A pool's lines and MPToken are its balances; they follow the pool, as they do when indexing afresh.
            foreach (DexAmmPool pool in delta.Pools.Values)
                AddPoolHoldings(pool);

            _offers = parent._offers;
            _books = parent._books;
            if (delta.Offers.Count > 0 || delta.Placed != null)
            {
                _offers = new Dictionary<string, DexOffer>(parent._offers, parent._offers.Comparer);
                _books = new Dictionary<BookKey, List<DexOffer>>(parent._books, parent._books.Comparer);
                HashSet<BookKey> copied = new HashSet<BookKey>();
                foreach (KeyValuePair<string, DexOffer> change in delta.Offers)
                {
                    DexOffer old = parent._offers[change.Key];
                    foreach (BookKey book in BooksOf(old))
                    {
                        // An offer whose remainder stays keeps its place: its quality is its directory's.
                        List<DexOffer> list = BookForWrite(book, copied);
                        int at = list.IndexOf(old);
                        if (change.Value != null)
                            list[at] = change.Value;
                        else
                            list.RemoveAt(at);
                    }

                    if (change.Value != null)
                        _offers[change.Key] = change.Value;
                    else
                        _offers.Remove(change.Key);
                }

                if (delta.Placed is { } placed)
                {
                    // Last of its quality, as an offer appended to the snapshot sorts.
                    foreach (BookKey book in BooksOf(placed))
                    {
                        List<DexOffer> list = BookForWrite(book, copied);
                        int at = list.Count;
                        while (at > 0 && list[at - 1].Quality.Value > placed.Quality.Value)
                            at--;

                        list.Insert(at, placed);
                    }

                    _offers[placed.Index] = placed;
                }

                // Only after the placement, which may refill a book a removal emptied: indexing
                // afresh holds no book without offers.
                foreach (BookKey book in copied)
                {
                    if (_books[book].Count == 0)
                        _books.Remove(book);
                }
            }

            _poolAccounts = parent._poolAccounts;
            _domains = parent._domains;
            _credentials = parent._credentials;
            _credentialsById = parent._credentialsById;
            if (delta.RemovedCredentials.Count > 0)
            {
                _credentials = new Dictionary<(string Subject, string Issuer, string Type), DexCredential>(parent._credentials, parent._credentials.Comparer);
                _credentialsById = new Dictionary<string, DexCredential>(parent._credentialsById, parent._credentialsById.Comparer);
                foreach (DexCredential removed in delta.RemovedCredentials)
                {
                    (string Subject, string Issuer, string Type) key = CredentialKey(removed.Subject, removed.Issuer, removed.CredentialType);
                    _credentials.Remove(key);
                    _credentialsById.Remove(DexIds.Credential(removed.Subject, removed.Issuer, key.Type));
                }
            }

            _partialBooks = delta.PartialBooks ?? parent._partialBooks;
            _readBooks = parent._readBooks;
        }

        /// <summary>
        /// The partly read books of the snapshot a transaction leaves: those of this one, and those
        /// its placed offer enters that were never read; null when there is none of the latter.
        /// </summary>
        internal Dictionary<BookKey, DexBook> PartialBooksWith(DexOffer placed)
        {
            if (_readBooks == null || placed == null)
                return null;

            Dictionary<BookKey, DexBook> books = new Dictionary<BookKey, DexBook>(_partialBooks);
            return AddUnreadBooks(books, placed) ? books : null;
        }

        private bool AddUnreadBooks(Dictionary<BookKey, DexBook> partial, DexOffer offer)
        {
            bool added = false;
            foreach (BookKey book in BooksOf(offer))
            {
                if (_readBooks.Contains(book) || partial.ContainsKey(book))
                    continue;

                partial[book] = new DexBook
                {
                    TakerPays = offer.TakerPays.Asset,
                    TakerGets = offer.TakerGets.Asset,
                    DomainId = string.Equals(book.Domain, BookKey.DomainKey(null), StringComparison.Ordinal) ? null : offer.DomainId,
                };
                added = true;
            }

            return added;
        }

        /// <summary>The worst quality among the offers the book was read with; null when it has none.</summary>
        private XrplQuality? WorstRead(BookKey book)
        {
            IReadOnlyList<DexOffer> offers = Book(book);
            for (int i = offers.Count - 1; i >= 0; i--)
            {
                if (!offers[i].EnteredLater)
                    return offers[i].Quality;
            }

            return null;
        }

        private static DexBook ReadDownTo(DexBook book, XrplQuality? quality) =>
            new DexBook { TakerPays = book.TakerPays, TakerGets = book.TakerGets, DomainId = book.DomainId, WorstReadQuality = quality };

        /// <summary>
        /// The books an offer sits in. Crossing, the taker pays what the offer asks for and gets
        /// what it gives. A domain offer sits in its domain's book; a hybrid one in the open book too.
        /// </summary>
        private static IEnumerable<BookKey> BooksOf(DexOffer offer)
        {
            if (string.IsNullOrEmpty(offer.DomainId) || offer.Hybrid)
                yield return BookKey.Of(offer.TakerPays.Asset, offer.TakerGets.Asset);
            if (!string.IsNullOrEmpty(offer.DomainId))
                yield return BookKey.Of(offer.TakerPays.Asset, offer.TakerGets.Asset, offer.DomainId);
        }

        /// <summary>A book's list this index owns, copied from the parent's on its first write.</summary>
        private List<DexOffer> BookForWrite(BookKey book, HashSet<BookKey> copied)
        {
            if (copied.Add(book))
            {
                List<DexOffer> list = _books.TryGetValue(book, out List<DexOffer> shared) ? new List<DexOffer>(shared) : new List<DexOffer>();
                _books[book] = list;
                return list;
            }

            return _books[book];
        }

        private void AddLine(DexTrustLine line)
        {
            if (XrplAmount.KindOf(line.Balance.Asset) != AmountKind.Iou)
                throw new NotSupportedException("A trust line holds an issued currency.");

            string peer = line.Balance.Asset.Issuer;
            LineKey key = LineKey.Of(line.Account, peer, line.Balance.Asset.Currency);
            LineSide side = new LineSide
            {
                Limit = line.Limit,
                QualityIn = line.QualityIn,
                QualityOut = line.QualityOut,
                NoRipple = line.NoRipple,
                Freeze = line.FrozenByAccount,
                Auth = line.Authorized,
                Reserve = line.Reserve,
            };
            LineSide peerSide = new LineSide
            {
                Limit = line.PeerLimit,
                QualityIn = line.PeerQualityIn,
                QualityOut = line.PeerQualityOut,
                NoRipple = line.PeerNoRipple,
                Freeze = line.Frozen,
                Auth = line.PeerAuthorized,
                Reserve = line.PeerReserve,
            };
            bool accountFirst = key.IsFirst(line.Account);
            if (_lines.ContainsKey(key))
            {
                throw new ArgumentException(
                    $"The trust line {key.First}/{key.Second} {key.Currency} is listed twice; describe it once, with the other side in its Peer properties.");
            }

            _lines[key] = new LineInfo
            {
                Key = key,
                First = accountFirst ? side : peerSide,
                Second = accountFirst ? peerSide : side,
                DeepFrozen = line.DeepFrozen,
                Balance = FirstView(key, line.Account, line.Balance),
            };
        }

        private void AddMptHolding(DexMptHolding holding)
        {
            (string, string) key = (holding.Account, DexAssets.MptKey(holding.MptIssuanceId));
            if (_mptHoldings.ContainsKey(key))
                throw new ArgumentException($"The MPT holding of {holding.Account} in {holding.MptIssuanceId} is listed twice.");

            _mptHoldings[key] = holding;
        }

        /// <summary>A pool's balances as what its account holds: its MPTokens and its lines to the issuers.</summary>
        private void AddPoolHoldings(DexAmmPool pool)
        {
            foreach (XrplAmount held in new[] { pool.Balance, pool.Balance2 })
            {
                if (held.Kind == AmountKind.Mpt)
                {
                    (string, string) holdingKey = (pool.Account, DexAssets.MptKey(held.Asset.MptIssuanceId));
                    _mptHoldings.TryGetValue(holdingKey, out DexMptHolding listed);
                    _mptHoldings[holdingKey] = new DexMptHolding
                    {
                        Account = pool.Account,
                        MptIssuanceId = holdingKey.Item2,
                        Amount = held.StMantissa,
                        Locked = listed?.Locked ?? false,
                        Authorized = true,
                    };
                    continue;
                }

                if (held.Kind != AmountKind.Iou)
                    continue;

                LineKey key = LineKey.Of(pool.Account, held.Asset.Issuer, held.Asset.Currency);
                _lines[key] = new LineInfo { Key = key, Balance = FirstView(key, pool.Account, held) };
            }
        }

        internal static (string Subject, string Issuer, string Type) CredentialKey(string subject, string issuer, string type) =>
            (subject, issuer, type.ToUpperInvariant());

        internal DexSnapshot Snapshot { get; }

        /// <summary>The snapshot's accounts by address.</summary>
        internal IReadOnlyDictionary<string, DexAccount> Accounts => _accounts;

        internal IReadOnlyDictionary<LineKey, LineInfo> Lines => _lines;

        /// <summary>The snapshot's offers by ledger index, in any case.</summary>
        internal IReadOnlyDictionary<string, DexOffer> Offers => _offers;

        internal IReadOnlyList<DexAmmPool> Pools => _pools;

        internal IReadOnlySet<string> PoolAccounts => _poolAccounts;

        /// <summary>The MPT issuances by upper-case issuance ID.</summary>
        internal IReadOnlyDictionary<string, DexMptIssuance> MptIssuances => _mptIssuances;

        /// <summary>The MPTokens by holder and upper-case issuance ID, the pools' among them.</summary>
        internal IReadOnlyDictionary<(string Account, string Id), DexMptHolding> MptHoldings => _mptHoldings;

        internal IReadOnlyDictionary<string, DexDomain> Domains => _domains;

        internal IReadOnlyDictionary<(string Subject, string Issuer, string Type), DexCredential> Credentials => _credentials;

        /// <summary>The credentials by ledger index, as a payment's <c>CredentialIDs</c> name them.</summary>
        internal IReadOnlyDictionary<string, DexCredential> CredentialsById => _credentialsById;

        internal IReadOnlyDictionary<BookKey, DexBook> PartialBooks => _partialBooks;

        /// <summary>Whether the loader built this snapshot and never read the book, so that nothing is known of it.</summary>
        internal bool NeverRead(BookKey book) => _readBooks != null && !_readBooks.Contains(book);

        /// <summary>The books that hold at least one offer.</summary>
        internal IEnumerable<BookKey> BookKeys => _books.Keys;

        /// <summary>A book's offers, better quality first; empty for a book the snapshot does not hold.</summary>
        internal IReadOnlyList<DexOffer> Book(BookKey book) =>
            _books.TryGetValue(book, out List<DexOffer> list) ? list : Array.Empty<DexOffer>();

        /// <summary>A balance seen from <paramref name="holder"/> turned to the line's first account's side.</summary>
        private static XrplAmount FirstView(LineKey key, string holder, XrplAmount balance)
        {
            IssuedCurrency firstAsset = new IssuedCurrency { Currency = key.Currency, Issuer = key.Second };
            return key.IsFirst(holder) ? balance.WithAsset(firstAsset) : (-balance).WithAsset(firstAsset);
        }

        private static void StableSortByQuality(List<DexOffer> offers)
        {
            // List.Sort is not stable: an insertion sort keeps the snapshot's order within a quality.
            for (int i = 1; i < offers.Count; i++)
            {
                DexOffer current = offers[i];
                int j = i - 1;
                while (j >= 0 && offers[j].Quality.Value > current.Quality.Value)
                {
                    offers[j + 1] = offers[j];
                    j--;
                }

                offers[j + 1] = current;
            }
        }
    }

    /// <summary>
    /// What a transaction wrote into a snapshot, entry by entry, for <see cref="DexIndex"/> to
    /// derive the next snapshot's index from the last one's. A null value removes the entry.
    /// </summary>
    internal sealed class DexIndexDelta
    {
        /// <summary>The accounts changed or created, by address.</summary>
        internal Dictionary<string, DexAccount> Accounts { get; } = new Dictionary<string, DexAccount>(StringComparer.Ordinal);

        internal Dictionary<LineKey, DexTrustLine> Lines { get; } = new Dictionary<LineKey, DexTrustLine>();

        /// <summary>The snapshot's offers that were crossed or removed, by ledger index.</summary>
        internal Dictionary<string, DexOffer> Offers { get; } = new Dictionary<string, DexOffer>(StringComparer.Ordinal);

        /// <summary>The offer the transaction placed; null for none.</summary>
        internal DexOffer Placed { get; set; }

        /// <summary>The partly read books of the new snapshot, when they differ from the last one's.</summary>
        internal Dictionary<BookKey, DexBook> PartialBooks { get; set; }

        /// <summary>The expired credentials the transaction deleted.</summary>
        internal HashSet<DexCredential> RemovedCredentials { get; } = new HashSet<DexCredential>();

        /// <summary>The pools whose balances moved, by pool account.</summary>
        internal Dictionary<string, DexAmmPool> Pools { get; } = new Dictionary<string, DexAmmPool>(StringComparer.Ordinal);

        /// <summary>The issuances whose outstanding amount moved, by upper-case issuance ID.</summary>
        internal Dictionary<string, DexMptIssuance> MptIssuances { get; } = new Dictionary<string, DexMptIssuance>(StringComparer.Ordinal);

        /// <summary>The MPTokens changed, created or deleted, by holder and upper-case issuance ID.</summary>
        internal Dictionary<(string Account, string Id), DexMptHolding> MptHoldings { get; } = new Dictionary<(string Account, string Id), DexMptHolding>();
    }

    /// <summary>
    /// The snapshot's accounts with those a transaction created on top: an account a payment
    /// creates exists for the rest of that evaluation, and never in the shared <see cref="DexIndex"/>.
    /// </summary>
    internal sealed class DexAccounts
    {
        private readonly DexWorld _world;
        private Dictionary<string, DexAccount> _created;

        internal DexAccounts(DexWorld world) => _world = world;

        internal DexAccount this[string address] =>
            TryGetValue(address, out DexAccount account) ? account : throw new KeyNotFoundException($"The account {address} is not in the snapshot.");

        /// <summary>The one lookup of an account: what it does not find, it tells the recorder.</summary>
        internal bool TryGetValue(string address, out DexAccount account)
        {
            if ((_created != null && _created.TryGetValue(address, out account)) || _world.Index.Accounts.TryGetValue(address, out account))
                return true;

            _world.Trace?.MissedAccount(_world.Snapshot.Knowledge, address);
            return false;
        }

        internal bool ContainsKey(string address) => TryGetValue(address, out _);

        internal void Create(DexAccount account)
        {
            _created ??= new Dictionary<string, DexAccount>(StringComparer.Ordinal);
            _created[account.Address] = account;
        }
    }

    /// <summary>What one view's payments did with one trust line (<c>DeferredCredits</c>' <c>Value</c>), from the first account's side.</summary>
    /// <param name="First">What the first account has sent.</param>
    /// <param name="Second">What the second account has sent.</param>
    /// <param name="Original">The balance before the first of those payments.</param>
    internal readonly record struct LineDebits(XrplAmount First, XrplAmount Second, XrplAmount Original);

    /// <summary>
    /// The debits of the trust lines for each view, as the node keeps them in each <c>PaymentSandbox</c>
    /// (xahaud: PaymentSandbox.cpp:45-170). Without <c>fixUniversalNumber</c> a sum of amounts cuts digits, so the
    /// order in which they are added shows, and one running sum is not enough. The entries of a view go when it is
    /// applied or thrown away. XRP needs none of this: drops are whole numbers, whose sum has one value.
    /// </summary>
    internal sealed class LayeredDebits
    {
        private readonly Dictionary<(DexView View, LineKey Line), LineDebits> _entries = new Dictionary<(DexView View, LineKey Line), LineDebits>();

        /// <summary>How many views and lines have an entry.</summary>
        internal int Count => _entries.Count;

        internal bool TryGet(DexView view, LineKey line, out LineDebits debits) => _entries.TryGetValue((view, line), out debits);

        /// <summary><c>credit</c>: a payment over the line inside <paramref name="view"/>.</summary>
        /// <param name="balance">The line's balance before this payment, from the first account's side.</param>
        internal void Credit(DexView view, LineKey line, bool fromFirst, XrplAmount amount, XrplAmount balance, LedgerRules rules)
        {
            if (!_entries.TryGetValue((view, line), out LineDebits debits))
            {
                XrplAmount zero = XrplAmount.Zero(balance.Asset);
                debits = new LineDebits(zero, zero, balance);
            }

            _entries[(view, line)] = fromFirst
                ? debits with { First = StepMath.Add(debits.First, amount, rules) }
                : debits with { Second = StepMath.Add(debits.Second, amount, rules) };
        }

        /// <summary>Forgets what <paramref name="view"/> sent over its lines.</summary>
        internal void Remove(DexView view, IEnumerable<LineKey> lines)
        {
            foreach (LineKey line in lines)
                _entries.Remove((view, line));
        }

        /// <summary>
        /// <c>apply</c>: what <paramref name="from"/> sent over its lines is added to what <paramref name="to"/> sent,
        /// whose amounts stand on the left of each sum and whose first balance stays.
        /// </summary>
        internal void Apply(DexView from, DexView to, IEnumerable<LineKey> lines, LedgerRules rules)
        {
            foreach (LineKey line in lines)
            {
                if (!_entries.Remove((from, line), out LineDebits added))
                    continue;

                _entries[(to, line)] = _entries.TryGetValue((to, line), out LineDebits debits)
                    ? debits with { First = StepMath.Add(debits.First, added.First, rules), Second = StepMath.Add(debits.Second, added.Second, rules) }
                    : added;
            }
        }
    }

    /// <summary>Which of the node's checks after the engine a result would end against.</summary>
    internal enum LedgerCheck : byte
    {
        /// <summary>None: a <c>tecINTERNAL</c> says that something could not be computed.</summary>
        None,

        /// <summary><c>ValidLockedBalance</c>: a line would end with less on it than is locked.</summary>
        LockedBalance,

        /// <summary><c>TransfersNotFrozen</c>: frozen funds would move.</summary>
        FrozenFunds,
    }

    /// <summary>
    /// One evaluation's world: the shared <see cref="DexIndex"/> of the snapshot, and what belongs
    /// to this evaluation alone - the fee, the accounts it created, the passes it recorded and
    /// whether it ran out of a partial book.
    /// </summary>
    internal sealed class DexWorld
    {
        /// <exception cref="ArgumentException">The snapshot lists a trust line or an MPT holding twice, or a hybrid offer names no domain.</exception>
        internal DexWorld(DexSnapshot snapshot, string feeAccount = null, ulong fee = 0, string feePayer = null)
            : this(DexIndex.Of(snapshot), feeAccount, fee, feePayer)
        {
        }

        internal DexWorld(DexIndex index, string feeAccount = null, ulong fee = 0, string feePayer = null)
        {
            Index = index ?? throw new ArgumentNullException(nameof(index));
            FeeAccount = feeAccount;
            FeePayer = feePayer ?? feeAccount;
            Fee = fee;
            Accounts = new DexAccounts(this);
            ReachedPartialBook = index.Snapshot.ReachedPartialBook;
        }

        internal DexIndex Index { get; }

        internal DexSnapshot Snapshot => Index.Snapshot;

        /// <summary>The account that paid the transaction's fee, charged before anything moves.</summary>
        internal string FeeAccount { get; }

        /// <summary>
        /// The account whose balance carries the fee (<c>STTx::getFeePayerID</c>): the sender, unless a
        /// delegate or a fee sponsor pays. <see cref="FeeAccount"/> stays the sender, whose sequence
        /// or ticket the transaction consumes.
        /// </summary>
        internal string FeePayer { get; }

        /// <summary>The fee, in drops.</summary>
        internal ulong Fee { get; }

        /// <summary>The transaction's <c>Sequence</c>; null when it gave none.</summary>
        internal uint? Sequence { get; init; }

        /// <summary>The transaction's <c>TicketSequence</c>; null when it uses its sequence instead.</summary>
        internal uint? TicketSequence { get; init; }

        internal DexAccounts Accounts { get; }

        /// <summary>The recorder of what this evaluation rests on; null when nobody asked.</summary>
        internal DexTrace Trace { get; init; }

        /// <summary>The debits of the trust lines for each view; null until a payment under rules that keep them.</summary>
        internal LayeredDebits Debits { get; set; }

        /// <summary>
        /// The expired credentials each outer view deleted, with the account whose reserve that
        /// released. Kept here, not in the view: a view is made for every offer crossed, and only the
        /// few outer ones, which are never applied to another, delete credentials.
        /// </summary>
        internal List<(DexView View, DexCredential Credential, string Owner)> RemovedCredentials { get; } = new List<(DexView, DexCredential, string)>();

        internal IReadOnlyDictionary<LineKey, LineInfo> Lines => Index.Lines;

        internal IReadOnlyDictionary<string, DexOffer> Offers => Index.Offers;

        internal IReadOnlyList<DexAmmPool> Pools => Index.Pools;

        internal IReadOnlySet<string> PoolAccounts => Index.PoolAccounts;

        /// <summary>The MPT issuances by upper-case issuance ID.</summary>
        internal IReadOnlyDictionary<string, DexMptIssuance> MptIssuances => Index.MptIssuances;

        /// <summary>The MPTokens by holder and upper-case issuance ID, the pools' among them.</summary>
        internal IReadOnlyDictionary<(string Account, string Id), DexMptHolding> MptHoldings => Index.MptHoldings;

        /// <summary>The issuance of an MPT; null when the snapshot does not hold it, as for one that does not exist.</summary>
        internal DexMptIssuance Issuance(IssuedCurrency mpt) =>
            MptIssuances.TryGetValue(DexAssets.MptKey(mpt.MptIssuanceId), out DexMptIssuance issuance) ? issuance : null;

        /// <summary>
        /// <c>transferRate(view, MPTID)</c>: 1,000,000,000 plus 10,000 per unit of the issuance's
        /// <c>TransferFee</c>; <see cref="OfferCrossing.QualityOne"/> for none.
        /// </summary>
        internal uint MptTransferRate(IssuedCurrency mpt)
        {
            DexMptIssuance issuance = Issuance(mpt);
            return issuance == null || issuance.TransferFee == 0
                ? OfferCrossing.QualityOne
                : OfferCrossing.QualityOne + 10_000u * issuance.TransferFee;
        }

        internal IReadOnlyDictionary<string, DexDomain> Domains => Index.Domains;

        internal IReadOnlyDictionary<(string Subject, string Issuer, string Type), DexCredential> Credentials => Index.Credentials;

        /// <summary>The credentials by ledger index, as a payment's <c>CredentialIDs</c> name them.</summary>
        internal IReadOnlyDictionary<string, DexCredential> CredentialsById => Index.CredentialsById;

        internal IReadOnlyDictionary<BookKey, DexBook> PartialBooks => Index.PartialBooks;

        /// <summary>
        /// Whether a book step saw past what was read of a book the snapshot holds only in part, here
        /// or in a transaction before this snapshot.
        /// </summary>
        internal bool ReachedPartialBook { get; set; }

        /// <summary>Whether the engine's passes are recorded in <see cref="Passes"/>: for the transaction evaluated, not for a path search's trial runs.</summary>
        internal bool RecordPasses { get; set; }

        /// <summary>The strands the engine tried, pass by pass, over every flow run against this world.</summary>
        internal List<FlowPass> Passes { get; } = new List<FlowPass>();

        internal IReadOnlyList<DexOffer> Book(IssuedCurrency @in, IssuedCurrency @out, string domain = null) =>
            Index.Book(BookKey.Of(@in, @out, domain));

        /// <summary>The offer a transaction names by its ledger index: one it does not find, it tells the recorder.</summary>
        internal bool TryGetNamedOffer(string index, out DexOffer offer)
        {
            if (Offers.TryGetValue(index, out offer))
                return true;

            Trace?.MissedOffer(Snapshot.Knowledge, index);
            return false;
        }

        /// <summary>
        /// A walk came past what was read of <paramref name="book"/>, or to a book of which nothing was read. A book
        /// with a price it was read down to is one read in part.
        /// </summary>
        internal void PastWhatWasRead(DexBook book)
        {
            ReachedPartialBook = true;
            Trace?.Need(new DexNeed(
                book.WorstReadQuality == null && Index.NeverRead(BookKey.Of(book.TakerPays, book.TakerGets, book.DomainId))
                    ? DexNeedKind.Book
                    : DexNeedKind.EndOfBook,
                null,
                null,
                null,
                book));
        }

        /// <summary>Whether the account is a pseudo-account: an AMM's, in this model.</summary>
        internal bool IsPseudoAccount(string account) => account != null && PoolAccounts.Contains(account);

        /// <summary>The credential <paramref name="subject"/> holds of this kind; null when it holds none.</summary>
        internal DexCredential Credential(string subject, string issuer, string type) =>
            Credentials.TryGetValue(DexIndex.CredentialKey(subject, issuer, type), out DexCredential credential) ? credential : null;

        /// <summary><c>credentials::checkExpired</c>: a credential is expired once the parent ledger closed after its expiration.</summary>
        internal bool Expired(DexCredential credential) =>
            credential.Expiration is { } expiration && Snapshot.ParentCloseTime > expiration;

        /// <summary><c>permissioned_dex::accountInDomain</c>: the owner, or a holder of an accepted, unexpired credential the domain accepts.</summary>
        internal bool AccountInDomain(string account, string domainId)
        {
            if (!Domains.TryGetValue(BookKey.DomainKey(domainId), out DexDomain domain))
                return false;
            if (string.Equals(domain.Owner, account, StringComparison.Ordinal))
                return true;

            foreach (DexCredentialType accepted in domain.AcceptedCredentials ?? Array.Empty<DexCredentialType>())
            {
                DexCredential credential = Credential(account, accepted.Issuer, accepted.CredentialType);
                if (credential != null && credential.Accepted && !Expired(credential))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// <c>credentials::validDomain</c> with the owner let through, as a transaction's checks
        /// run it: null for a member, <c>tecEXPIRED</c> when only expired credentials match, and
        /// <c>tecNO_AUTH</c> or <c>tecOBJECT_NOT_FOUND</c> otherwise.
        /// </summary>
        /// <param name="domainId">The domain.</param>
        /// <param name="subject">The account checked.</param>
        /// <param name="ownerIsMember">
        /// Whether the owner passes without a credential, as the transactions' checks let it;
        /// false for <c>credentials::validDomain</c> itself, as an MPT's <c>requireAuth</c> calls it.
        /// </param>
        internal string ValidDomain(string domainId, string subject, bool ownerIsMember = true)
        {
            if (!Domains.TryGetValue(BookKey.DomainKey(domainId), out DexDomain domain))
                return "tecOBJECT_NOT_FOUND";
            if (ownerIsMember && string.Equals(domain.Owner, subject, StringComparison.Ordinal))
                return null;

            bool foundExpired = false;
            foreach (DexCredentialType accepted in domain.AcceptedCredentials ?? Array.Empty<DexCredentialType>())
            {
                DexCredential credential = Credential(subject, accepted.Issuer, accepted.CredentialType);
                if (credential == null)
                    continue;
                if (Expired(credential))
                {
                    foundExpired = true;
                    continue;
                }

                if (credential.Accepted)
                    return null;
            }

            return foundExpired ? "tecEXPIRED" : "tecNO_AUTH";
        }

        /// <summary>The pool that trades these two assets; null when there is none.</summary>
        internal DexAmmPool Pool(IssuedCurrency a, IssuedCurrency b)
        {
            foreach (DexAmmPool pool in Pools)
            {
                if ((XrplAmount.SameAsset(pool.Balance.Asset, a) && XrplAmount.SameAsset(pool.Balance2.Asset, b)) ||
                    (XrplAmount.SameAsset(pool.Balance.Asset, b) && XrplAmount.SameAsset(pool.Balance2.Asset, a)))
                {
                    return pool;
                }
            }

            return null;
        }

        /// <summary>
        /// <c>getLPTokenPoolAssets</c>: the two assets of the pool whose LP token
        /// <paramref name="asset"/> is, or null when it is no pool's LP token the snapshot holds.
        /// </summary>
        internal (IssuedCurrency Asset, IssuedCurrency Asset2)? LpTokenPoolAssets(IssuedCurrency asset)
        {
            if (XrplAmount.KindOf(asset) != AmountKind.Iou || !PoolAccounts.Contains(asset.Issuer))
                return null;

            foreach (DexAmmPool pool in Pools)
            {
                if (!string.Equals(pool.Account, asset.Issuer, StringComparison.Ordinal))
                    continue;

                if (pool.LpTokenCurrency != null && !string.Equals(pool.LpTokenCurrency, asset.Currency, StringComparison.OrdinalIgnoreCase))
                    return null;

                return (pool.Balance.Asset, pool.Balance2.Asset);
            }

            return null;
        }

        /// <summary>
        /// <c>checkLPTokenAuthorization</c>: null when <paramref name="account"/> may hold the LP
        /// token <paramref name="asset"/> - it passes <c>requireAuth</c> (weak, as in
        /// <c>AMMDeposit</c>) for both pool assets - or when the asset is no pool's LP token. A
        /// missing issued-currency issuer fails closed with <c>tecNO_ISSUER</c>.
        /// </summary>
        internal string CheckLpTokenAuthorization(DexView view, string account, IssuedCurrency asset) =>
            LpTokenPoolAssets(asset) is { } poolAssets ? CheckLpTokenAuthorization(view, account, poolAssets) : null;

        /// <summary><c>checkLPTokenAuthorization</c> against the pool assets themselves.</summary>
        internal string CheckLpTokenAuthorization(DexView view, string account, (IssuedCurrency Asset, IssuedCurrency Asset2) poolAssets)
        {
            string Authorized(IssuedCurrency poolAsset)
            {
                if (XrplAmount.KindOf(poolAsset) == AmountKind.Iou && !AccountExists(poolAsset.Issuer))
                    return "tecNO_ISSUER";

                return view.RequireAuth(account, poolAsset, MptAuth.Weak);
            }

            return Authorized(poolAssets.Asset) ?? Authorized(poolAssets.Asset2);
        }

        /// <summary>The issuer's transfer rate, <see cref="OfferCrossing.QualityOne"/> for none.</summary>
        internal uint TransferRate(string issuer)
        {
            if (issuer == null || !Accounts.TryGetValue(issuer, out DexAccount account) || account.TransferRate == 0)
                return OfferCrossing.QualityOne;

            return account.TransferRate;
        }

        /// <summary>Whether the account exists: in the snapshot, or an AMM's.</summary>
        internal bool AccountExists(string account) => account != null && (Accounts.ContainsKey(account) || PoolAccounts.Contains(account));
    }

    /// <summary>What an account holds of one asset, as a view reads it.</summary>
    internal sealed class Holding
    {
        /// <summary>The balance now.</summary>
        internal XrplAmount Current { get; set; }

        /// <summary>What the account has sent since the transaction began: <c>DeferredCredits</c>' debits.</summary>
        internal XrplAmount Debits { get; set; }

        /// <summary>Whether the trust line exists; XRP always does.</summary>
        internal bool Exists { get; set; }

        internal Holding Copy() => new Holding { Current = Current, Debits = Debits, Exists = Exists };
    }

    /// <summary>A trust line's balance while the transaction runs, and what each side has sent.</summary>
    internal sealed class LineState
    {
        /// <summary>The balance from the first account's side.</summary>
        internal XrplAmount Balance { get; set; }

        internal XrplAmount FirstDebits { get; set; }

        internal XrplAmount SecondDebits { get; set; }

        internal bool Exists { get; set; }

        /// <summary>The first account's settings, its reserve flag as the transaction left it.</summary>
        internal LineSide First { get; set; } = LineSide.Default;

        internal LineSide Second { get; set; } = LineSide.Default;

        internal bool DeepFrozen { get; set; }

        internal LineState Copy() =>
            new LineState
            {
                Balance = Balance,
                FirstDebits = FirstDebits,
                SecondDebits = SecondDebits,
                Exists = Exists,
                First = First,
                Second = Second,
                DeepFrozen = DeepFrozen,
            };
    }

    /// <summary>An account's owner count while a crossing runs, and the largest it has been (<c>ownerCountHook</c>).</summary>
    internal sealed class OwnerCounts
    {
        internal long Actual { get; set; }

        internal long Max { get; set; }

        internal OwnerCounts Copy() => new OwnerCounts { Actual = Actual, Max = Max };
    }

    /// <summary>An MPToken while the transaction runs, and what its holder has sent since it began.</summary>
    internal sealed class MptHoldingState
    {
        internal long Amount { get; set; }

        /// <summary><c>DeferredCredits</c>' debits of the holder (<c>creditMPT</c>).</summary>
        internal long Debits { get; set; }

        internal bool Exists { get; set; }

        /// <summary>Whether the transaction created the MPToken (<c>checkCreateMPT</c>).</summary>
        internal bool Created { get; set; }

        internal bool Locked { get; set; }

        internal bool Authorized { get; set; }

        internal MptHoldingState Copy() => (MptHoldingState)MemberwiseClone();
    }

    /// <summary>An MPT issuance while the transaction runs, and what its issuer has issued and given of its own since it began.</summary>
    internal sealed class IssuanceState
    {
        internal ulong Outstanding { get; set; }

        /// <summary><c>DeferredCredits</c>' issuer credit: what the issuer sent to holders.</summary>
        internal long Credit { get; set; }

        /// <summary>What the issuer's own offers gave (<c>issuerSelfDebitMPT</c>).</summary>
        internal long SelfDebit { get; set; }

        internal IssuanceState Copy() => (IssuanceState)MemberwiseClone();
    }

    /// <summary>What <c>requireAuth</c> asks of an MPToken (<c>AuthType</c>).</summary>
    internal enum MptAuth
    {
        /// <summary>A holder needs an MPToken, as <c>Legacy</c> does for an MPT.</summary>
        Strong,

        /// <summary>A missing MPToken passes; it is created when the MPT arrives.</summary>
        Weak,
    }

    /// <summary>What is left of an offer while a crossing runs, and what was taken of it.</summary>
    internal sealed class OfferState
    {
        internal XrplAmount TakerPays { get; set; }

        internal XrplAmount TakerGets { get; set; }

        /// <summary>What the offer received: the sum of what was taken of its <c>TakerPays</c>.</summary>
        internal XrplAmount FilledTakerPays { get; set; }

        /// <summary>What the offer gave: the sum of what was taken of its <c>TakerGets</c>.</summary>
        internal XrplAmount FilledTakerGets { get; set; }

        internal bool Deleted { get; set; }

        internal OfferRemovalReason? Reason { get; set; }

        internal OfferState Copy() => new OfferState
        {
            TakerPays = TakerPays,
            TakerGets = TakerGets,
            FilledTakerPays = FilledTakerPays,
            FilledTakerGets = FilledTakerGets,
            Deleted = Deleted,
            Reason = Reason,
        };
    }

    /// <summary>
    /// A layer of changes over a snapshot, as rippled's <c>PaymentSandbox</c> layers over a
    /// ledger: reads fall through to the parent, writes stay here until <see cref="ApplyTo"/>.
    /// Balances follow <c>DeferredCredits</c> - what an account receives during the transaction
    /// cannot be spent in it - and the owner count used for the reserve never drops below the
    /// largest it reached.
    /// </summary>
    internal sealed class DexView
    {
        private static readonly IssuedCurrency XrpAsset = new IssuedCurrency { Currency = "XRP" };

        private readonly Dictionary<string, Holding> _xrp = new Dictionary<string, Holding>(StringComparer.Ordinal);
        private readonly Dictionary<LineKey, LineState> _lines = new Dictionary<LineKey, LineState>();
        private readonly Dictionary<string, OfferState> _offers = new Dictionary<string, OfferState>(StringComparer.Ordinal);
        private readonly Dictionary<string, OwnerCounts> _counts = new Dictionary<string, OwnerCounts>(StringComparer.Ordinal);
        private readonly Dictionary<(string Account, string Id), MptHoldingState> _mpts = new Dictionary<(string Account, string Id), MptHoldingState>();
        private readonly Dictionary<string, IssuanceState> _issuances = new Dictionary<string, IssuanceState>(StringComparer.Ordinal);
        private readonly List<FillRecord> _fills = new List<FillRecord>();
        private readonly DexView _parent;

        internal DexView(DexWorld world, LedgerRules rules)
        {
            World = world;
            Rules = rules;
        }

        internal DexView(DexView parent)
        {
            _parent = parent;
            World = parent.World;
            Rules = parent.Rules;
        }

        internal DexWorld World { get; }

        internal LedgerRules Rules { get; }

        internal uint ParentCloseTime => World.Snapshot.ParentCloseTime;

        /// <summary>The expired credentials deleted in this view.</summary>
        internal IEnumerable<DexCredential> RemovedCredentials =>
            World.RemovedCredentials.Where(removed => removed.View == this).Select(removed => removed.Credential);

        /// <summary>
        /// <c>credentials::removeExpired</c> under <c>verifyValidDomain</c>: the expired credentials of
        /// <paramref name="subject"/> that the domain accepts are deleted before a domain transaction
        /// runs, releasing the reserve of whoever owns each - the subject once it accepted it, the
        /// issuer until then. Only under <c>fixCleanup3_4_0</c>, and never for the domain's owner.
        /// </summary>
        internal void RemoveExpiredCredentials(string domainId, string subject)
        {
            if (!Rules.FixCleanup3_4_0 || !World.Domains.TryGetValue(BookKey.DomainKey(domainId), out DexDomain domain) ||
                string.Equals(domain.Owner, subject, StringComparison.Ordinal))
            {
                return;
            }

            foreach (DexCredentialType accepted in domain.AcceptedCredentials ?? Array.Empty<DexCredentialType>())
            {
                RemoveIfExpired(World.Credential(subject, accepted.Issuer, accepted.CredentialType));
            }
        }

        /// <summary>
        /// <c>credentials::removeExpired</c> under <c>verifyDepositPreauth</c>: the expired ones of a
        /// payment's <c>CredentialIDs</c> are deleted, and the payment answers <c>tecEXPIRED</c>.
        /// </summary>
        internal void RemovePresentedCredentials(IEnumerable<string> ids)
        {
            foreach (string id in ids)
            {
                if (World.CredentialsById.TryGetValue(id, out DexCredential credential))
                    RemoveIfExpired(credential);
            }
        }

        /// <summary><c>credentials::deleteSLE</c> of an expired credential, outside any payment sandbox.</summary>
        private void RemoveIfExpired(DexCredential credential)
        {
            if (credential == null || !World.Expired(credential) || RemovedCredentials.Contains(credential))
                return;

            string owner = credential.Accepted ? credential.Subject : credential.Issuer;
            World.RemovedCredentials.Add((this, credential, owner));
            AdjustOwnerCount(owner, -1);
            SettleOwnerCount(owner);
        }

        /// <summary>Takes the deletions back, for a result that keeps none of the transaction but offer removals (<c>tecKILLED</c>).</summary>
        internal void RestoreCredentials()
        {
            foreach ((DexView view, DexCredential _, string owner) in World.RemovedCredentials)
            {
                if (view == this)
                    AdjustOwnerCount(owner, 1);
            }

            World.RemovedCredentials.RemoveAll(removed => removed.View == this);
        }

        /// <summary>Ends a layer that is not applied: nothing reads it again.</summary>
        internal void Discard() => World.Debits?.Remove(this, _lines.Keys);

        /// <summary>Writes this layer's changes into its parent. The layer is not read afterwards.</summary>
        internal void ApplyTo(DexView parent)
        {
            foreach (KeyValuePair<string, Holding> entry in _xrp)
                parent._xrp[entry.Key] = entry.Value.Copy();
            foreach (KeyValuePair<LineKey, LineState> entry in _lines)
                parent._lines[entry.Key] = entry.Value.Copy();
            World.Debits?.Apply(this, parent, _lines.Keys, Rules);
            foreach (KeyValuePair<string, OfferState> entry in _offers)
                parent._offers[entry.Key] = entry.Value.Copy();
            foreach (KeyValuePair<string, OwnerCounts> entry in _counts)
                parent._counts[entry.Key] = entry.Value.Copy();
            foreach (KeyValuePair<(string Account, string Id), MptHoldingState> entry in _mpts)
                parent._mpts[entry.Key] = entry.Value.Copy();
            foreach (KeyValuePair<string, IssuanceState> entry in _issuances)
                parent._issuances[entry.Key] = entry.Value.Copy();

            // Moved, not copied: a fill belongs to one view of a chain.
            parent._fills.AddRange(_fills);
            _fills.Clear();
        }

        /// <summary>A fill this view took, before its pass and strand are known.</summary>
        internal void RecordFill(FillRecord fill) => _fills.Add(fill);

        /// <summary>The fills this view recorded and has not yet passed on.</summary>
        internal IReadOnlyList<FillRecord> OwnFills => _fills;

        /// <summary>Every fill of this view and its parents, oldest first.</summary>
        internal List<FillRecord> AllFills()
        {
            List<List<FillRecord>> layers = new List<List<FillRecord>>();
            for (DexView view = this; view != null; view = view._parent)
                layers.Add(view._fills);

            List<FillRecord> all = new List<FillRecord>();
            for (int i = layers.Count - 1; i >= 0; i--)
                all.AddRange(layers[i]);

            return all;
        }

        /// <summary>Both sides of every trust line, and every XRP balance, this view or a parent has written.</summary>
        internal IEnumerable<HoldingKey> TouchedHoldings()
        {
            HashSet<HoldingKey> keys = new HashSet<HoldingKey>();
            for (DexView view = this; view != null; view = view._parent)
            {
                foreach (string account in view._xrp.Keys)
                    keys.Add(new HoldingKey(account, "XRP", string.Empty));
                foreach (LineKey line in view._lines.Keys)
                {
                    keys.Add(new HoldingKey(line.First, line.Currency, line.Second));
                    keys.Add(new HoldingKey(line.Second, line.Currency, line.First));
                }

                // An issuer's "balance" of its own MPT is the negated OutstandingAmount.
                foreach ((string account, string id) in view._mpts.Keys)
                    keys.Add(HoldingKey.OfMpt(account, id));
                foreach (string id in view._issuances.Keys)
                    keys.Add(HoldingKey.OfMpt(DexAssets.MptIssuer(id), id));
            }

            return keys;
        }

        /// <summary>The MPTokens this view or a parent has created, as holder and issuance.</summary>
        internal IEnumerable<(string Account, string Id)> CreatedMpTokens()
        {
            HashSet<(string, string)> created = new HashSet<(string, string)>();
            for (DexView view = this; view != null; view = view._parent)
            {
                foreach (KeyValuePair<(string Account, string Id), MptHoldingState> entry in view._mpts)
                {
                    if (ReadMpt(entry.Key.Account, entry.Key.Id).Created)
                        created.Add(entry.Key);
                }
            }

            return created;
        }

        /// <summary>The holding as the snapshot has it, before the transaction's fee.</summary>
        internal XrplAmount SnapshotBalance(HoldingKey key)
        {
            XrplAmount start = Initial(key).Current;
            if (key.Issuer.Length == 0 && string.Equals(key.Account, World.FeePayer, StringComparison.Ordinal) &&
                World.Accounts.TryGetValue(key.Account, out DexAccount account))
            {
                return XrplAmount.FromUnits(start.Asset, AmountKind.Xrp, checked((long)account.Balance));
            }

            return start;
        }

        // ---- offers ----

        internal OfferState Offer(string index)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._offers.TryGetValue(index, out OfferState state))
                    return state;
            }

            DexOffer offer = World.Offers[index];
            return new OfferState
            {
                TakerPays = offer.TakerPays,
                TakerGets = offer.TakerGets,
                FilledTakerPays = XrplAmount.Zero(offer.TakerPays.Asset),
                FilledTakerGets = XrplAmount.Zero(offer.TakerGets.Asset),
            };
        }

        /// <summary><c>TOffer::consume</c>: the offer reduced by what was taken from it.</summary>
        internal void ConsumeOffer(string index, XrplAmount consumedIn, XrplAmount consumedOut)
        {
            OfferState state = OfferForWrite(index);
            if (consumedIn > state.TakerPays)
                throw new InvalidOperationException("can't consume more than is available.");
            if (consumedOut > state.TakerGets)
                throw new InvalidOperationException("can't produce more than is available.");

            state.TakerPays = StepMath.Subtract(state.TakerPays, consumedIn, Rules);
            state.TakerGets = StepMath.Subtract(state.TakerGets, consumedOut, Rules);
            state.FilledTakerPays = StepMath.Add(state.FilledTakerPays, consumedIn, Rules);
            state.FilledTakerGets = StepMath.Add(state.FilledTakerGets, consumedOut, Rules);
        }

        /// <summary><c>offerDelete</c>: the offer leaves the book and its owner owns one object less.</summary>
        internal void DeleteOffer(string index, OfferRemovalReason reason)
        {
            OfferState state = OfferForWrite(index);
            if (state.Deleted)
                return;

            state.Deleted = true;
            state.Reason = reason;
            AdjustOwnerCount(World.Offers[index].Account, -1);
        }

        private OfferState OfferForWrite(string index)
        {
            if (!_offers.TryGetValue(index, out OfferState state))
                _offers[index] = state = Offer(index).Copy();

            return state;
        }

        // ---- balances ----

        /// <summary>What <see cref="HoldingKey.Account"/> holds: its XRP, or its side of the line to <see cref="HoldingKey.Issuer"/>.</summary>
        internal Holding Read(HoldingKey key)
        {
            if (key.IsMpt)
                return MptHoldingOf(key, ReadMpt(key.Account, key.Currency), ReadIssuance(key.Currency));

            if (key.Issuer.Length == 0)
                return ReadXrp(key.Account);

            if (string.Equals(key.Account, key.Issuer, StringComparison.Ordinal))
            {
                IssuedCurrency own = new IssuedCurrency { Currency = key.Currency, Issuer = key.Issuer };
                return new Holding { Current = XrplAmount.Zero(own), Debits = XrplAmount.Zero(own), Exists = false };
            }

            LineKey line = LineKey.Of(key.Account, key.Issuer, key.Currency);
            return SideOf(line, key.Account, ReadLine(line));
        }

        private Holding Initial(HoldingKey key)
        {
            if (key.IsMpt)
                return MptHoldingOf(key, InitialMpt(key.Account, key.Currency), InitialIssuance(key.Currency));

            if (key.Issuer.Length == 0)
                return InitialXrp(key.Account);

            LineKey line = LineKey.Of(key.Account, key.Issuer, key.Currency);
            return SideOf(line, key.Account, InitialLine(line));
        }

        private static Holding SideOf(LineKey line, string account, LineState state)
        {
            IssuedCurrency asset = new IssuedCurrency { Currency = line.Currency, Issuer = line.PeerOf(account) };
            bool first = line.IsFirst(account);
            XrplAmount balance = first ? state.Balance : -state.Balance;
            XrplAmount debits = first ? state.FirstDebits : state.SecondDebits;
            return new Holding { Current = balance.WithAsset(asset), Debits = debits.WithAsset(asset), Exists = state.Exists };
        }

        private Holding ReadXrp(string account)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._xrp.TryGetValue(account, out Holding holding))
                    return holding;
            }

            return InitialXrp(account);
        }

        private Holding InitialXrp(string account)
        {
            bool exists = World.Accounts.TryGetValue(account, out DexAccount dex);
            XrplAmount balance = XrplAmount.Zero(XrpAsset);
            if (exists)
            {
                ulong drops = dex.Balance;
                if (string.Equals(account, World.FeePayer, StringComparison.Ordinal))
                    drops = drops >= World.Fee ? drops - World.Fee : 0;
                balance = XrplAmount.FromUnits(XrpAsset, AmountKind.Xrp, checked((long)drops));
            }

            foreach (DexAmmPool pool in World.Pools)
            {
                if (string.Equals(pool.Account, account, StringComparison.Ordinal))
                    balance = PoolBalance(pool, XrpAsset) ?? balance;
            }

            return new Holding { Current = balance, Debits = XrplAmount.Zero(XrpAsset), Exists = exists };
        }

        private LineState ReadLine(LineKey line)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._lines.TryGetValue(line, out LineState state))
                    return state;
            }

            return InitialLine(line);
        }

        private LineState InitialLine(LineKey line)
        {
            IssuedCurrency asset = new IssuedCurrency { Currency = line.Currency, Issuer = line.Second };
            XrplAmount zero = XrplAmount.Zero(asset);
            if (World.Lines.TryGetValue(line, out LineInfo info))
            {
                return new LineState
                {
                    Balance = info.Balance,
                    FirstDebits = zero,
                    SecondDebits = zero,
                    Exists = true,
                    First = info.First,
                    Second = info.Second,
                    DeepFrozen = info.DeepFrozen,
                };
            }

            World.Trace?.MissedLine(World.Snapshot.Knowledge, line);
            return new LineState { Balance = zero, FirstDebits = zero, SecondDebits = zero, Exists = false };
        }

        /// <summary>Whether the holding was there before the transaction: the account for XRP, the line or the MPToken otherwise.</summary>
        internal bool ExistedBefore(HoldingKey key) =>
            !key.IsMpt && key.Issuer.Length == 0 ? World.Index.Accounts.ContainsKey(key.Account) : Initial(key).Exists;

        private static XrplAmount? PoolBalance(DexAmmPool pool, IssuedCurrency asset)
        {
            if (XrplAmount.SameAsset(pool.Balance.Asset, asset))
                return pool.Balance;
            if (XrplAmount.SameAsset(pool.Balance2.Asset, asset))
                return pool.Balance2;
            return null;
        }

        /// <summary>Whether the trust line between the two accounts exists now.</summary>
        internal bool LineExists(string a, string b, string currency) =>
            !string.Equals(a, b, StringComparison.Ordinal) && ReadLine(LineKey.Of(a, b, currency)).Exists;

        /// <summary>The line's settings as they stand now; null when there is no such line.</summary>
        internal LineInfo LineInfo(string a, string b, string currency)
        {
            if (string.Equals(a, b, StringComparison.Ordinal))
                return null;

            LineKey key = LineKey.Of(a, b, currency);
            LineState state = ReadLine(key);
            return state.Exists
                ? new LineInfo { Key = key, First = state.First, Second = state.Second, DeepFrozen = state.DeepFrozen, Balance = state.Balance }
                : null;
        }

        /// <summary>Whether the line existed before the transaction.</summary>
        internal bool LineExistedBefore(LineKey key) => InitialLine(key).Exists;

        /// <summary>The trust lines this view or a parent has written.</summary>
        internal IEnumerable<LineKey> TouchedLines()
        {
            HashSet<LineKey> keys = new HashSet<LineKey>();
            for (DexView view = this; view != null; view = view._parent)
                keys.UnionWith(view._lines.Keys);

            return keys;
        }

        /// <summary>Whether the line exists now.</summary>
        internal bool LineExistsNow(LineKey key) => ReadLine(key).Exists;

        /// <summary>The line as it stands now, settings and balance.</summary>
        internal LineState LineNow(LineKey key) => ReadLine(key);

        /// <summary>The accounts whose XRP or owner count this view or a parent has written.</summary>
        internal IEnumerable<string> TouchedAccounts()
        {
            HashSet<string> accounts = new HashSet<string>(StringComparer.Ordinal);
            for (DexView view = this; view != null; view = view._parent)
            {
                accounts.UnionWith(view._xrp.Keys);
                accounts.UnionWith(view._counts.Keys);
            }

            return accounts;
        }

        /// <summary>The offers this view or a parent has written, by ledger index.</summary>
        internal IReadOnlySet<string> TouchedOffers()
        {
            HashSet<string> offers = new HashSet<string>(StringComparer.Ordinal);
            for (DexView view = this; view != null; view = view._parent)
                offers.UnionWith(view._offers.Keys);

            return offers;
        }

        /// <summary>The MPTokens this view or a parent has written, by holder and upper-case issuance ID.</summary>
        internal IEnumerable<(string Account, string Id)> TouchedMpTokens()
        {
            HashSet<(string, string)> tokens = new HashSet<(string, string)>();
            for (DexView view = this; view != null; view = view._parent)
                tokens.UnionWith(view._mpts.Keys);

            return tokens;
        }

        /// <summary>The issuances this view or a parent has written, by upper-case issuance ID.</summary>
        internal IEnumerable<string> TouchedIssuances()
        {
            HashSet<string> issuances = new HashSet<string>(StringComparer.Ordinal);
            for (DexView view = this; view != null; view = view._parent)
                issuances.UnionWith(view._issuances.Keys);

            return issuances;
        }

        /// <summary>The MPToken as it stands now.</summary>
        internal MptHoldingState MpTokenNow(string account, string id) => ReadMpt(account, id);

        /// <summary>The issuance's <c>OutstandingAmount</c> now.</summary>
        internal ulong OutstandingNow(string id) => ReadIssuance(id).Outstanding;

        /// <summary>
        /// <c>accountSend</c> without a transfer fee: <c>rippleCredit</c> on the trust line between
        /// the two accounts for an issued currency, or XRP between an account and the empty account.
        /// </summary>
        internal void Send(string from, string to, XrplAmount amount)
        {
            if (amount.IsZero || string.Equals(from, to, StringComparison.Ordinal))
                return;

            if (amount.Kind == AmountKind.Mpt)
            {
                if (SendMpt(from, to, amount) is { } failed)
                    throw new FlowFailedException(failed, "MPT send failed.");
                return;
            }

            if (amount.Kind == AmountKind.Xrp)
            {
                if (from.Length != 0)
                {
                    Holding sender = XrpForWrite(from);
                    sender.Current = StepMath.Subtract(sender.Current, amount, Rules);
                    sender.Debits = StepMath.Add(sender.Debits, amount, Rules);
                }

                if (to.Length != 0)
                {
                    Holding receiver = XrpForWrite(to);
                    receiver.Current = StepMath.Add(receiver.Current, amount, Rules);
                }

                return;
            }

            LineKey line = LineKey.Of(from, to, amount.Asset.Currency);
            LineState state = LineForWrite(line);
            XrplAmount moved = amount.WithAsset(state.Balance.Asset);
            bool fromFirst = line.IsFirst(from);
            if (Rules.LayeredDebits)
                (World.Debits ??= new LayeredDebits()).Credit(this, line, fromFirst, moved, state.Balance, Rules);

            if (!state.Exists)
            {
                // trustCreate: the receiver owns the new line, which ripples as each account's
                // DefaultRipple says.
                state.Exists = true;
                state.DeepFrozen = false;
                LineSide receiver = new LineSide { Reserve = true, NoRipple = !DefaultRipple(to) };
                LineSide sender = new LineSide { NoRipple = !DefaultRipple(from) };
                state.First = fromFirst ? sender : receiver;
                state.Second = fromFirst ? receiver : sender;
                AdjustOwnerCount(to, 1);
            }

            // The sender's view of the balance, before and after.
            XrplAmount before = fromFirst ? state.Balance : -state.Balance;
            if (fromFirst)
            {
                state.Balance = StepMath.Subtract(state.Balance, moved, Rules);
                state.FirstDebits = StepMath.Add(state.FirstDebits, moved, Rules);
            }
            else
            {
                state.Balance = StepMath.Add(state.Balance, moved, Rules);
                state.SecondDebits = StepMath.Add(state.SecondDebits, moved, Rules);
            }

            XrplAmount after = fromFirst ? state.Balance : -state.Balance;
            ReleaseReserve(state, from, fromFirst, before, after);
        }

        /// <summary>
        /// <c>directSendNoFeeIOU</c>'s cleanup: a sender whose positive balance is gone, and whose
        /// side of the line holds nothing but defaults, stops paying the line's reserve; the line
        /// is deleted when its balance is zero and the receiver does not pay a reserve for it either.
        /// </summary>
        private void ReleaseReserve(LineState state, string from, bool fromFirst, XrplAmount before, XrplAmount after)
        {
            LineSide sender = fromFirst ? state.First : state.Second;
            LineSide receiver = fromFirst ? state.Second : state.First;
            if (!StepMath.IsPositive(before) || StepMath.IsPositive(after) || !sender.Reserve || !sender.AtDefaults(DefaultRipple(from)))
                return;

            AdjustOwnerCount(from, -1);
            sender = sender with { Reserve = false };
            if (fromFirst)
                state.First = sender;
            else
                state.Second = sender;

            if (after.IsZero && !receiver.Reserve)
                state.Exists = false;
        }

        private bool DefaultRipple(string account) =>
            World.Accounts.TryGetValue(account, out DexAccount dex) && dex.DefaultRipple;

        private Holding XrpForWrite(string account)
        {
            if (!_xrp.TryGetValue(account, out Holding holding))
                _xrp[account] = holding = ReadXrp(account).Copy();

            return holding;
        }

        private LineState LineForWrite(LineKey line)
        {
            if (!_lines.TryGetValue(line, out LineState state))
                _lines[line] = state = ReadLine(line).Copy();

            return state;
        }

        /// <summary>
        /// <c>balanceHook</c>: the balance less what was received during the transaction - the
        /// balance before it, less what has been sent since - and never more than the balance now.
        /// Of a trust line, <c>accountHolds</c> first takes off what is locked on it.
        /// </summary>
        internal XrplAmount Spendable(HoldingKey key)
        {
            // Of XRP only the reserve arithmetic of XrpLiquid asks this, with the owner count of the same account.
            if (World.Trace is { } trace && key.Issuer.Length == 0 && !key.IsMpt)
                trace.NativeRead(key.Account);

            if ((Rules.LockedBalances || Rules.LayeredDebits) && !key.IsMpt && key.Issuer.Length != 0 &&
                !string.Equals(key.Account, key.Issuer, StringComparison.Ordinal))
            {
                return SpendableOfLine(key);
            }

            Holding holding = Read(key);
            XrplAmount original = Initial(key).Current;
            XrplAmount usable = StepMath.Subtract(original, holding.Debits, Rules);
            XrplAmount result = StepMath.Min(holding.Current, StepMath.Min(usable, original));
            if (key.Issuer.Length == 0 && result.IsNegative)
                return XrplAmount.Zero(result.Asset);

            return result;
        }

        // Apart from Spendable, which the XRP Ledger runs for every offer: it has neither locks nor layered debits.
        private XrplAmount SpendableOfLine(HoldingKey key)
        {
            Holding holding = Read(key);
            LineKey line = LineKey.Of(key.Account, key.Issuer, key.Currency);
            bool first = line.IsFirst(key.Account);
            XrplAmount current = Rules.LockedBalances && holding.Exists ? WithoutLocked(line, first, holding.Current) : holding.Current;
            if (Rules.LayeredDebits)
                return LayeredSpendable(line, first, current);

            XrplAmount original = Initial(key).Current;
            XrplAmount usable = StepMath.Subtract(original, holding.Debits, Rules);
            return StepMath.Min(current, StepMath.Min(usable, original));
        }

        /// <summary>
        /// The balance of one side of a line less its lock (xahaud: View.cpp:356-392). A result below zero or above the
        /// balance is zero, which is what the issuer of the token always gets: its balance is not above zero.
        /// </summary>
        private XrplAmount WithoutLocked(LineKey line, bool first, XrplAmount balance)
        {
            if (World.Snapshot.Locks is not { } locks || !locks.TryGetValue(line, out XrplAmount locked) || locked.IsZero)
                return balance;

            XrplAmount spendable = StepMath.Subtract(balance, (first ? locked : -locked).WithAsset(balance.Asset), Rules);
            return spendable.IsNegative || spendable > balance ? XrplAmount.Zero(balance.Asset) : spendable;
        }

        /// <summary>
        /// <c>PaymentSandbox::balanceHook</c> of a trust line (xahaud: PaymentSandbox.cpp:175-223): the debits are added
        /// from this view outward, and the result is the smallest of the amount now, the outermost first balance less
        /// those debits and every first balance on the way. Without an entry it is the amount now, whatever the balance
        /// was before the transaction: with a lock the two differ.
        /// </summary>
        private XrplAmount LayeredSpendable(LineKey line, bool first, XrplAmount amount)
        {
            if (World.Debits is not { } debits)
                return amount;

            XrplAmount sent = XrplAmount.Zero(amount.Asset);
            XrplAmount original = amount;
            XrplAmount smallest = amount;
            for (DexView view = this; view != null; view = view._parent)
            {
                if (!debits.TryGet(view, line, out LineDebits entry))
                    continue;

                sent = StepMath.Add(sent, (first ? entry.First : entry.Second).WithAsset(amount.Asset), Rules);
                original = (first ? entry.Original : -entry.Original).WithAsset(amount.Asset);
                smallest = StepMath.Min(smallest, original);
            }

            return StepMath.Min(amount, StepMath.Min(StepMath.Subtract(original, sent, Rules), smallest));
        }

        /// <summary>
        /// The check of the node after the engine that refuses the lines this view leaves. Such a result is not quoted.
        /// </summary>
        /// <remarks>
        /// <c>ValidLockedBalance</c> (xahaud: InvariantCheck.cpp:1960-1996): a line may not end with less than is locked
        /// on it. <c>TransfersNotFrozen</c> (xahaud: InvariantCheck.cpp:700-958): where the same token of an account was
        /// both sent and received, that account's global freeze and the freeze flags of its own side of each line forbid
        /// the move. A snapshot does not say which side deep-froze a line, so a deep freeze of either side counts.
        /// </remarks>
        internal LedgerCheck EndsAgainstLedgerChecks()
        {
            if (!Rules.LockedBalances && !Rules.LayeredDebits)
                return LedgerCheck.None;

            IEnumerable<LineKey> lines = TouchedLines();
            foreach (LineKey key in lines)
            {
                LineState state = ReadLine(key);
                if (Rules.LockedBalances && World.Snapshot.Locks is { } locks && locks.TryGetValue(key, out XrplAmount locked) && !locked.IsZero)
                {
                    XrplAmount balance = state.Balance.WithAsset(locked.Asset);
                    if (locked.IsNegative ? balance > locked : balance < locked)
                        return LedgerCheck.LockedBalance;
                }

                // The rules that keep debits by layer are those of the node that makes these checks.
                if (Rules.LayeredDebits && MovesFrozenFunds(key, state, lines))
                    return LedgerCheck.FrozenFunds;
            }

            return LedgerCheck.None;
        }

        // Each account of a line is asked as the issuer of the other one, and the flags of its own side count
        // (xahaud: InvariantCheck.cpp:914-916, :937-938).
        private bool MovesFrozenFunds(LineKey key, LineState state, IEnumerable<LineKey> lines)
        {
            int change = BalanceChangeOf(key, state);
            if (change == 0)
                return false;

            // The second account as the issuer: the first one sends when the balance falls. And the other way round.
            return Refused(key.Second, state.Second, change < 0) || Refused(key.First, state.First, change > 0);

            // The account is asked for only where it issues what moved: the other account of a line holds, and its
            // freeze decides nothing.
            bool Refused(string issuer, LineSide issuerSide, bool sends)
            {
                bool flagged = state.DeepFrozen || (sends && issuerSide.Freeze);

                // The ordinary case, an account that is there and froze nothing, is answered without reading the lines.
                if (!flagged && World.Index.Accounts.TryGetValue(issuer, out DexAccount known) && !known.GlobalFreeze)
                    return false;

                return SendsAndReceives(issuer, key.Currency, lines) &&
                       (flagged || (World.Accounts.TryGetValue(issuer, out DexAccount account) && account.GlobalFreeze));
            }
        }

        /// <summary>Whether the lines of one token of <paramref name="issuer"/> include a holder that sent and one that received.</summary>
        private bool SendsAndReceives(string issuer, string currency, IEnumerable<LineKey> lines)
        {
            bool sends = false;
            bool receives = false;
            foreach (LineKey key in lines)
            {
                bool first = key.IsFirst(issuer);
                if (!string.Equals(key.Currency, currency, StringComparison.Ordinal) || (!first && !string.Equals(key.Second, issuer, StringComparison.Ordinal)))
                    continue;

                int change = BalanceChangeOf(key, ReadLine(key));
                if (change == 0)
                    continue;

                // The balance is the first account's: the holder's side is the other one of the issuer.
                if (first ? change > 0 : change < 0)
                    sends = true;
                else
                    receives = true;
            }

            return sends && receives;
        }

        /// <summary>The sign of the change of the first account's balance, in the node's arithmetic.</summary>
        private int BalanceChangeOf(LineKey key, LineState state)
        {
            XrplAmount after = state.Exists ? state.Balance : XrplAmount.Zero(state.Balance.Asset);
            XrplAmount change = StepMath.Subtract(after, InitialLine(key).Balance.WithAsset(after.Asset), Rules);
            return change.IsZero ? 0 : change.IsNegative ? -1 : 1;
        }

        /// <summary>What the pool's account holds, frozen assets excepted (<c>ammAccountHolds</c>).</summary>
        internal XrplAmount PoolHolds(DexAmmPool pool, IssuedCurrency asset)
        {
            bool frozen = XrplAmount.SameAsset(pool.Balance.Asset, asset) ? pool.AssetFrozen : pool.Asset2Frozen;
            if (frozen || (DexAssets.IsMpt(asset) && IsFrozen(pool.Account, asset)))
                return XrplAmount.Zero(asset);

            return Read(HoldingKey.Of(pool.Account, asset)).Current.WithAsset(asset);
        }

        // ---- MPTs ----

        private static Holding MptHoldingOf(HoldingKey key, MptHoldingState holding, IssuanceState issuance)
        {
            IssuedCurrency asset = DexAssets.Mpt(key.Currency);
            XrplAmount zero = XrplAmount.Zero(asset);
            if (string.Equals(key.Account, key.Issuer, StringComparison.Ordinal))
            {
                // The issuer holds no MPToken; what it has issued is its debt.
                return new Holding { Current = XrplAmount.FromUnits(asset, AmountKind.Mpt, -checked((long)issuance.Outstanding)), Debits = zero, Exists = true };
            }

            return new Holding
            {
                Current = XrplAmount.FromUnits(asset, AmountKind.Mpt, holding.Amount),
                Debits = XrplAmount.FromUnits(asset, AmountKind.Mpt, holding.Debits),
                Exists = holding.Exists,
            };
        }

        private MptHoldingState ReadMpt(string account, string id)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._mpts.TryGetValue((account, id), out MptHoldingState state))
                    return state;
            }

            return InitialMpt(account, id);
        }

        private MptHoldingState InitialMpt(string account, string id) =>
            World.MptHoldings.TryGetValue((account, id), out DexMptHolding holding)
                ? new MptHoldingState { Amount = checked((long)holding.Amount), Exists = true, Locked = holding.Locked, Authorized = holding.Authorized }
                : new MptHoldingState();

        private IssuanceState ReadIssuance(string id)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._issuances.TryGetValue(id, out IssuanceState state))
                    return state;
            }

            return InitialIssuance(id);
        }

        private IssuanceState InitialIssuance(string id) =>
            new IssuanceState { Outstanding = World.MptIssuances.TryGetValue(id, out DexMptIssuance issuance) ? issuance.OutstandingAmount : 0 };

        private MptHoldingState MptForWrite(string account, string id)
        {
            if (!_mpts.TryGetValue((account, id), out MptHoldingState state))
                _mpts[(account, id)] = state = ReadMpt(account, id).Copy();

            return state;
        }

        private IssuanceState IssuanceForWrite(string id)
        {
            if (!_issuances.TryGetValue(id, out IssuanceState state))
                _issuances[id] = state = ReadIssuance(id).Copy();

            return state;
        }

        /// <summary><c>maxMPTAmount</c>: the issuance's <c>MaximumAmount</c>, or the protocol's maximum.</summary>
        private static long MaxMptAmount(DexMptIssuance issuance) =>
            checked((long)(issuance.MaximumAmount ?? XrplAmount.MaxMptAmount));

        /// <summary><c>maxMPTAmount</c> of the MPT's issuance; zero when the snapshot does not hold it.</summary>
        internal long MaxMptAmount(IssuedCurrency mpt) =>
            World.Issuance(mpt) is { } issuance ? MaxMptAmount(issuance) : 0;

        /// <summary><c>availableMPTAmount</c>: what the issuer may still issue now.</summary>
        private long Available(DexMptIssuance issuance) =>
            MaxMptAmount(issuance) - checked((long)ReadIssuance(DexAssets.MptKey(issuance.MptIssuanceId)).Outstanding);

        /// <summary><c>availableMPTAmount</c> before the transaction.</summary>
        private static long AvailableBefore(DexMptIssuance issuance) =>
            MaxMptAmount(issuance) - checked((long)issuance.OutstandingAmount);

        /// <summary><c>holdingExists</c>: the issuer always holds its own MPT; anyone else through an MPToken.</summary>
        internal bool MptHoldingExists(string account, IssuedCurrency mpt)
        {
            string id = DexAssets.MptKey(mpt.MptIssuanceId);
            return string.Equals(account, DexAssets.MptIssuer(id), StringComparison.Ordinal) || ReadMpt(account, id).Exists;
        }

        /// <summary>Whether the account has an MPToken of the MPT now; the issuer never has one.</summary>
        internal bool MpTokenExists(string account, IssuedCurrency mpt) => ReadMpt(account, DexAssets.MptKey(mpt.MptIssuanceId)).Exists;

        /// <summary><c>isGlobalFrozen</c> of an MPT: its issuance is locked.</summary>
        internal bool IsMptGlobalLocked(IssuedCurrency mpt) => World.Issuance(mpt)?.Locked == true;

        /// <summary><c>isIndividualFrozen</c> of an MPT: the account's MPToken is locked.</summary>
        internal bool IsMptIndividualLocked(string account, IssuedCurrency mpt)
        {
            MptHoldingState holding = ReadMpt(account, DexAssets.MptKey(mpt.MptIssuanceId));
            return holding.Exists && holding.Locked;
        }

        /// <summary>
        /// <c>accountHolds</c> of an MPT. The issuer, asked for its full balance, has what it may
        /// still issue; a holder what its MPToken holds - nothing when it is locked or unauthorized,
        /// as asked - and under <c>MPTokensV2</c> less what it received during the transaction
        /// (<c>balanceHookMPT</c>).
        /// </summary>
        internal XrplAmount AccountHoldsMpt(string account, IssuedCurrency mpt, bool zeroIfFrozen, bool zeroIfUnauthorized, bool fullBalance)
        {
            string id = DexAssets.MptKey(mpt.MptIssuanceId);
            IssuedCurrency asset = DexAssets.Mpt(id);
            DexMptIssuance issuance = World.Issuance(asset);
            if (fullBalance && string.Equals(account, DexAssets.MptIssuer(id), StringComparison.Ordinal))
            {
                if (issuance == null)
                    return XrplAmount.Zero(asset);

                long available = Available(issuance);
                if (!Rules.MPTokensV2)
                    return XrplAmount.FromUnits(asset, AmountKind.Mpt, available);

                // The issuer's orig balance is what it could issue before the transaction.
                long issued = ReadIssuance(id).Credit;
                return Hooked(asset, available, AvailableBefore(issuance), issued);
            }

            MptHoldingState holding = ReadMpt(account, id);
            long amount = 0;
            if (holding.Exists && !(zeroIfFrozen && IsFrozen(account, asset)))
            {
                amount = holding.Amount;
                if (zeroIfUnauthorized)
                {
                    bool unauthorized = Rules.LargeNumbers
                        ? RequireMptAuth(account, asset, MptAuth.Strong) != null
                        : issuance != null && issuance.RequireAuth && !holding.Authorized;
                    if (unauthorized)
                        amount = 0;
                }
            }

            if (!Rules.MPTokensV2)
                return XrplAmount.FromUnits(asset, AmountKind.Mpt, amount);

            return Hooked(asset, amount, InitialMpt(account, id).Amount, holding.Debits);
        }

        /// <summary><c>balanceHookMPT</c>: the balance less what was received during the transaction, never below zero.</summary>
        private static XrplAmount Hooked(IssuedCurrency asset, long amount, long before, long debits)
        {
            long adjusted = Math.Min(amount, Math.Min(before - debits, before));
            return adjusted > 0 ? XrplAmount.FromUnits(asset, AmountKind.Mpt, adjusted) : XrplAmount.Zero(asset);
        }

        /// <summary>
        /// <c>issuerFundsToSelfIssue</c>: what an issuer's own offers may still give of its MPT -
        /// what it could issue before the transaction less what those offers gave
        /// (<c>balanceHookSelfIssueMPT</c>).
        /// </summary>
        internal XrplAmount IssuerFundsToSelfIssue(IssuedCurrency mpt)
        {
            string id = DexAssets.MptKey(mpt.MptIssuanceId);
            IssuedCurrency asset = DexAssets.Mpt(id);
            if (World.Issuance(asset) is not { } issuance)
                return XrplAmount.Zero(asset);

            long left = AvailableBefore(issuance) - ReadIssuance(id).SelfDebit;
            return left > 0 ? XrplAmount.FromUnits(asset, AmountKind.Mpt, left) : XrplAmount.Zero(asset);
        }

        /// <summary><c>issuerSelfDebitHookMPT</c>: an issuer's own offer gave <paramref name="amount"/> of its MPT.</summary>
        internal void IssuerSelfDebit(IssuedCurrency mpt, XrplAmount amount)
        {
            IssuanceState state = IssuanceForWrite(DexAssets.MptKey(mpt.MptIssuanceId));
            state.SelfDebit = checked(state.SelfDebit + (long)amount.StMantissa);
        }

        /// <summary>
        /// <c>checkCreateMPT</c>: the MPToken an account needs to receive the MPT, created with
        /// its flags clear and one more object for its owner when it has none.
        /// </summary>
        internal void CreateMpToken(string account, IssuedCurrency mpt)
        {
            string id = DexAssets.MptKey(mpt.MptIssuanceId);
            if (string.Equals(account, DexAssets.MptIssuer(id), StringComparison.Ordinal) || ReadMpt(account, id).Exists)
                return;

            MptHoldingState holding = MptForWrite(account, id);
            holding.Exists = true;
            holding.Created = true;
            holding.Amount = 0;
            holding.Locked = false;
            holding.Authorized = false;
            AdjustOwnerCount(account, 1);
        }

        /// <summary>
        /// <c>directSendNoFeeMPT</c>: the MPT moves between the issuer and a holder, the issuance's
        /// <c>OutstandingAmount</c> following it. Null on success, otherwise the failure:
        /// <c>tecPATH_DRY</c> when issuing would overflow, <c>tecINSUFFICIENT_FUNDS</c> when the
        /// holder holds too little, <c>tecNO_AUTH</c> when a holder has no MPToken.
        /// </summary>
        internal string SendMpt(string from, string to, XrplAmount amount)
        {
            string id = DexAssets.MptKey(amount.Asset.MptIssuanceId);
            if (World.MptIssuances.TryGetValue(id, out DexMptIssuance issuance) == false)
                return "tecOBJECT_NOT_FOUND";

            string issuer = DexAssets.MptIssuer(id);
            long amt = checked((long)amount.StMantissa);
            long maximum = MaxMptAmount(issuance);
            IssuanceState state = IssuanceForWrite(id);
            ulong outstanding = state.Outstanding;

            if (string.Equals(from, issuer, StringComparison.Ordinal))
            {
                // AllowMPTOverflow::Yes: OutstandingAmount may pass MaximumAmount for a while.
                if (Rules.MPTokensV2 && (amt > maximum || outstanding > ulong.MaxValue - (ulong)amt))
                    return "tecPATH_DRY";

                state.Outstanding = outstanding + (ulong)amt;
            }
            else
            {
                MptHoldingState sender = MptForWrite(from, id);
                if (!sender.Exists)
                    return "tecNO_AUTH";
                if (sender.Amount < amt)
                    return "tecINSUFFICIENT_FUNDS";

                CreditHook(from, issuer, id, amt, state);
                sender.Amount -= amt;
            }

            if (string.Equals(to, issuer, StringComparison.Ordinal))
            {
                if (outstanding < (ulong)amt)
                    return "tecINTERNAL";

                state.Outstanding = outstanding - (ulong)amt;
            }
            else
            {
                MptHoldingState receiver = MptForWrite(to, id);
                if (!receiver.Exists)
                    return "tecNO_AUTH";

                CreditHook(from, issuer, id, amt, state);
                receiver.Amount = checked(receiver.Amount + amt);
            }

            return null;
        }

        /// <summary><c>creditHookMPT</c>: the issuer's issues add to its credit, a holder's sends to its debits.</summary>
        private void CreditHook(string from, string issuer, string id, long amount, IssuanceState state)
        {
            if (string.Equals(from, issuer, StringComparison.Ordinal))
            {
                state.Credit = checked(state.Credit + amount);
                return;
            }

            MptHoldingState sender = MptForWrite(from, id);
            sender.Debits = checked(sender.Debits + amount);
        }

        // ---- owner counts ----

        private OwnerCounts Counts(string account)
        {
            for (DexView view = this; view != null; view = view._parent)
            {
                if (view._counts.TryGetValue(account, out OwnerCounts counts))
                    return counts;
            }

            long initial = World.Accounts.TryGetValue(account, out DexAccount dex) ? dex.OwnerCount : 0;

            // Transactor::apply deletes the ticket before doApply, outside any payment sandbox: the
            // reserve it held is free for everything the transaction does.
            if (initial > 0 && World.TicketSequence != null && string.Equals(account, World.FeeAccount, StringComparison.Ordinal))
                initial--;

            return new OwnerCounts { Actual = initial, Max = initial };
        }

        private void AdjustOwnerCount(string account, int delta)
        {
            if (!_counts.TryGetValue(account, out OwnerCounts counts))
                _counts[account] = counts = Counts(account).Copy();

            long next = Math.Max(0, counts.Actual + delta);
            counts.Max = Math.Max(counts.Max, Math.Max(counts.Actual, next));
            counts.Actual = next;
        }

        /// <summary>
        /// Forgets the highest owner count of <paramref name="account"/>, after a change the node
        /// makes outside a payment sandbox: only there does it remember one.
        /// </summary>
        internal void SettleOwnerCount(string account)
        {
            if (_counts.TryGetValue(account, out OwnerCounts counts))
                counts.Max = counts.Actual;
        }

        /// <summary>The owner count the reserve is computed from during the transaction.</summary>
        internal long ReserveOwnerCount(string account)
        {
            OwnerCounts counts = Counts(account);
            return Math.Max(counts.Actual, counts.Max);
        }

        /// <summary>The owner count as the ledger holds it, which placing the offer checks.</summary>
        internal long OwnerCount(string account) => Counts(account).Actual;

        // ---- funds ----

        /// <summary>
        /// <c>xrpLiquid</c>: the spendable XRP above the reserve, the owner count adjusted by
        /// <paramref name="ownerCountAdjustment"/>.
        /// </summary>
        internal XrplAmount XrpLiquid(string account, int ownerCountAdjustment = 0)
        {
            if (!World.Accounts.ContainsKey(account))
                return XrplAmount.Zero(XrpAsset);

            long ownerCount = Math.Max(0, ReserveOwnerCount(account) + ownerCountAdjustment);
            decimal reserve = World.Snapshot.ReserveBase + (decimal)World.Snapshot.ReserveIncrement * ownerCount;
            XrplAmount balance = Spendable(HoldingKey.Of(account, XrpAsset));
            decimal drops = balance.StMantissa;
            if (drops < reserve)
                return XrplAmount.Zero(XrpAsset);

            return XrplAmount.FromUnits(XrpAsset, AmountKind.Xrp, (long)(drops - reserve));
        }

        /// <summary>
        /// Whether the issuer or the line freezes <paramref name="account"/>'s holding
        /// (<c>isFrozen</c>); for an MPT, whether the issuance or the account's MPToken is locked.
        /// </summary>
        internal bool IsFrozen(string account, IssuedCurrency asset)
        {
            if (XrplAmount.KindOf(asset) == AmountKind.Mpt)
                return IsMptGlobalLocked(asset) || IsMptIndividualLocked(account, asset);
            if (XrplAmount.KindOf(asset) != AmountKind.Iou)
                return false;
            if (World.Accounts.TryGetValue(asset.Issuer, out DexAccount issuer) && issuer.GlobalFreeze)
                return true;
            if (string.Equals(account, asset.Issuer, StringComparison.Ordinal))
                return false;

            LineInfo info = LineInfo(account, asset.Issuer, asset.Currency);
            return info != null && info.Side(asset.Issuer).Freeze;
        }

        /// <summary><c>isDeepFrozen</c>: for an MPT, which a lock stops both ways, the same as <see cref="IsFrozen"/>.</summary>
        internal bool IsDeepFrozen(string account, IssuedCurrency asset)
        {
            if (XrplAmount.KindOf(asset) == AmountKind.Mpt)
                return IsFrozen(account, asset);
            if (XrplAmount.KindOf(asset) != AmountKind.Iou || string.Equals(account, asset.Issuer, StringComparison.Ordinal))
                return false;

            LineInfo info = LineInfo(account, asset.Issuer, asset.Currency);
            return info != null && info.DeepFrozen;
        }

        /// <summary>
        /// <c>requireAuth</c> with <c>AuthType::Legacy</c>: null when <paramref name="account"/>
        /// may hold <paramref name="asset"/>, otherwise <c>tecNO_LINE</c> or <c>tecNO_AUTH</c>.
        /// An issuer without <c>lsfRequireAuth</c> lets anyone hold its currency.
        /// </summary>
        internal string RequireAuth(string account, IssuedCurrency asset, MptAuth mptAuth = MptAuth.Strong)
        {
            if (XrplAmount.KindOf(asset) == AmountKind.Mpt)
                return RequireMptAuth(account, asset, mptAuth);
            if (XrplAmount.KindOf(asset) != AmountKind.Iou || string.Equals(account, asset.Issuer, StringComparison.Ordinal))
                return null;
            if (!World.Accounts.TryGetValue(asset.Issuer, out DexAccount issuer) || !issuer.RequireAuth)
                return null;

            LineInfo line = LineInfo(account, asset.Issuer, asset.Currency);
            if (line == null)
                return "tecNO_LINE";
            if (line.Side(asset.Issuer).Auth)
                return null;

            // A pseudo-account only holds assets for the object that owns it.
            if (Rules.FixCleanup3_4_0 && World.IsPseudoAccount(account))
                return null;

            return "tecNO_AUTH";
        }

        /// <summary>
        /// <c>requireAuth</c> of an MPT: null when <paramref name="account"/> may hold it, otherwise
        /// <c>tecOBJECT_NOT_FOUND</c> for an unknown issuance or <c>tecNO_AUTH</c> (or a domain's
        /// <c>tecEXPIRED</c>). The issuer is always authorized; a pseudo-account holds for its
        /// object. <see cref="MptAuth.Weak"/> lets a missing MPToken through.
        /// </summary>
        /// <remarks>Vault shares, whose issuer is a vault, are not modelled: their underlying asset's authorization is not checked.</remarks>
        internal string RequireMptAuth(string account, IssuedCurrency mpt, MptAuth authType)
        {
            DexMptIssuance issuance = World.Issuance(mpt);
            if (issuance == null)
                return "tecOBJECT_NOT_FOUND";

            string id = DexAssets.MptKey(mpt.MptIssuanceId);
            if (string.Equals(account, DexAssets.MptIssuer(id), StringComparison.Ordinal))
                return null;

            // SingleAssetVault or MPTokensV2 exempt a pseudo-account; fixCleanup3_3_0 does it first.
            bool exempt = Rules.LargeNumbers && World.IsPseudoAccount(account);
            if (Rules.FixCleanup3_3_0 && exempt)
                return null;

            MptHoldingState token = ReadMpt(account, id);
            if (!token.Exists && authType == MptAuth.Strong)
                return "tecNO_AUTH";

            if (!string.IsNullOrEmpty(issuance.DomainId))
            {
                string domain = World.ValidDomain(issuance.DomainId, account, ownerIsMember: false);
                if (domain == null || !token.Exists)
                    return domain;
            }

            if (!Rules.FixCleanup3_3_0 && exempt)
                return null;

            return issuance.RequireAuth && (!token.Exists || !token.Authorized) ? "tecNO_AUTH" : null;
        }

        /// <summary><c>canTrade</c>: null for anything but an MPT whose issuance lets it trade on the DEX.</summary>
        internal string CanTrade(IssuedCurrency asset)
        {
            if (!DexAssets.IsMpt(asset))
                return null;

            DexMptIssuance issuance = World.Issuance(asset);
            if (issuance == null)
                return "tecOBJECT_NOT_FOUND";

            return issuance.CanTrade ? null : "tecNO_PERMISSION";
        }

        /// <summary><c>canTransfer</c>: an MPT moves between holders only when its issuance allows it; to or from the issuer always.</summary>
        internal string CanTransfer(IssuedCurrency mpt, string from, string to)
        {
            DexMptIssuance issuance = World.Issuance(mpt);
            if (issuance == null)
                return "tecOBJECT_NOT_FOUND";

            string issuer = DexAssets.MptIssuer(mpt.MptIssuanceId);
            if (string.Equals(from, issuer, StringComparison.Ordinal) || string.Equals(to, issuer, StringComparison.Ordinal))
                return null;

            return issuance.CanTransfer ? null : "tecNO_AUTH";
        }

        /// <summary>
        /// <c>canTransferLPToken</c>: null unless <paramref name="lpTokenIssuer"/> is an AMM account
        /// and a pool asset is an MPT that may not move from <paramref name="from"/> to
        /// <paramref name="to"/>, in which case the <c>canTransfer</c> error. Like rippled, it reads
        /// the issuer's AMM only, not the LP token's currency.
        /// </summary>
        internal string CanTransferLpToken(string from, string to, string lpTokenIssuer)
        {
            if (string.IsNullOrEmpty(lpTokenIssuer) || !World.PoolAccounts.Contains(lpTokenIssuer))
                return null;

            foreach (DexAmmPool pool in World.Pools)
            {
                if (!string.Equals(pool.Account, lpTokenIssuer, StringComparison.Ordinal))
                    continue;

                foreach (IssuedCurrency poolAsset in new[] { pool.Balance.Asset, pool.Balance2.Asset })
                {
                    if (XrplAmount.KindOf(poolAsset) == AmountKind.Mpt && CanTransfer(poolAsset, from, to) is { } refused)
                        return refused;
                }

                return null;
            }

            return null;
        }

        /// <summary><c>accountHolds</c> with <c>ZeroIfFrozen</c> (and for an MPT <c>ZeroIfUnauthorized</c>).</summary>
        internal XrplAmount AccountHolds(string account, IssuedCurrency asset)
        {
            if (XrplAmount.KindOf(asset) == AmountKind.Mpt)
                return AccountHoldsMpt(account, asset, zeroIfFrozen: true, zeroIfUnauthorized: true, fullBalance: false);
            if (XrplAmount.KindOf(asset) == AmountKind.Xrp)
                return XrpLiquid(account);

            HoldingKey key = HoldingKey.Of(account, asset);
            if (!Read(key).Exists || IsFrozen(account, asset) || IsDeepFrozen(account, asset))
                return XrplAmount.Zero(asset);

            // getLineIfUsable (rippled #7418): an LP token with an untransferable MPT in its pool is not spendable.
            if (CanTransferLpToken(account, account, asset.Issuer) != null)
                return XrplAmount.Zero(asset);

            return Spendable(key).WithAsset(asset);
        }

        /// <summary>
        /// <c>accountFunds</c>: <paramref name="whenIssuer"/> for the issuer of an issued currency,
        /// what is left to issue for the issuer of an MPT, otherwise <see cref="AccountHolds"/>.
        /// </summary>
        internal XrplAmount AccountFunds(string account, XrplAmount whenIssuer)
        {
            if (whenIssuer.Kind == AmountKind.Mpt)
                return AccountHoldsMpt(account, whenIssuer.Asset, zeroIfFrozen: true, zeroIfUnauthorized: true, fullBalance: true);
            if (whenIssuer.Kind == AmountKind.Iou && string.Equals(account, whenIssuer.Asset.Issuer, StringComparison.Ordinal))
                return whenIssuer;

            return AccountHolds(account, whenIssuer.Asset);
        }

        /// <summary><c>transferRate</c> as a step sees it: none for XRP or when the issuer is <paramref name="strandDestination"/>.</summary>
        internal uint Rate(IssuedCurrency asset, string strandDestination)
        {
            if (XrplAmount.KindOf(asset) == AmountKind.Xrp || string.Equals(asset.Issuer, strandDestination, StringComparison.Ordinal))
                return OfferCrossing.QualityOne;

            return World.TransferRate(asset.Issuer);
        }
    }
}
