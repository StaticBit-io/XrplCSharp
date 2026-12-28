using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;

using Xrpl.AddressCodec;
using Xrpl.Amounts;

using static Xrpl.Models.Common.Common;

namespace Xahau.Quotes.Loading;

/// <summary>An object of the ledger as far as it is known: there, proven absent (a null value) or unknown.</summary>
internal readonly record struct Loaded<T>(bool IsKnown, T? Value)
    where T : XahauLedgerEntry;

/// <summary>A book as far as it was read, and the depth it was asked for.</summary>
internal sealed record LoadedBook(BookPart Part, int Depth);

/// <summary>What holds for the whole of a market.</summary>
internal sealed record MarketContext(
    XahauMarketLedger Ledger,
    XahauMarketRules MarketRules,
    EngineRules Rules,
    ulong ReserveBase,
    ulong ReserveIncrement,
    IReadOnlyList<XahauTransaction> Transactions)
{
    /// <summary>
    /// Whether each of the transactions is one alone on the loaded ledger, as the ways of one payment are; else they are
    /// a plan, each on the state that the one before leaves.
    /// </summary>
    internal bool AreAlternatives { get; init; }
}

/// <summary>
/// What was loaded of one ledger: the snapshot of the engine, and what is outside it. Immutable. Each thing is there,
/// proven absent or unknown; what is unknown is in neither the snapshot nor what the snapshot proves absent.
/// </summary>
internal sealed class MarketState
{
    private readonly Dictionary<MarketNeed, XahauLedgerEntry?> _entries;
    private readonly Dictionary<MarketNeed, LoadedBook> _books;
    private readonly Dictionary<string, DexAccount> _accounts;
    private readonly Dictionary<LineKey, DexTrustLine> _lines;
    private readonly HashSet<MarketNeed> _usedTickets;

    internal MarketState(
        MarketContext context,
        IReadOnlyDictionary<MarketNeed, XahauLedgerEntry?> entries,
        IReadOnlyDictionary<MarketNeed, LoadedBook> books,
        IReadOnlyCollection<MarketNeed> unknown)
    {
        Context = context;
        _entries = new Dictionary<MarketNeed, XahauLedgerEntry?>(entries);
        _books = new Dictionary<MarketNeed, LoadedBook>(books);
        Unknown = unknown.ToList().AsReadOnly();
        _usedTickets = new HashSet<MarketNeed>();
        Snapshot = Build();
        _accounts = Index(Snapshot.Accounts);
        _lines = Index(Snapshot.TrustLines);
    }

    // What was loaded is shared and never changed; the snapshot and the tickets that are gone are what differs.
    private MarketState(MarketState before, DexSnapshot after, MarketNeed? usedTicket)
    {
        Context = before.Context;
        _entries = before._entries;
        _books = before._books;
        Unknown = before.Unknown;
        _usedTickets = new HashSet<MarketNeed>(before._usedTickets);
        if (usedTicket is not null)
            _usedTickets.Add(usedTicket);
        Snapshot = after;
        _accounts = Index(after.Accounts);
        _lines = Index(after.TrustLines);
    }

    /// <summary>
    /// The state that a transaction leaves. <see cref="Find{T}"/> and <see cref="Book"/> still answer about the loaded
    /// ledger; what the transaction changed is in the snapshot and in <see cref="IsUsedTicket"/>.
    /// </summary>
    /// <param name="after">The snapshot that the engine gives.</param>
    /// <param name="usedTicket">The ticket that the transaction used; null when it used none.</param>
    internal MarketState Followed(DexSnapshot after, MarketNeed? usedTicket) => new(this, after, usedTicket);

    /// <summary>Whether a transaction since the loaded ledger used this ticket.</summary>
    internal bool IsUsedTicket(MarketNeed ticket) => _usedTickets.Contains(ticket);

    /// <summary>The account in the snapshot; null when it is not there, absent or unknown.</summary>
    internal DexAccount? Account(string address) => _accounts.GetValueOrDefault(address);

    /// <summary>The line in the snapshot; null when it is not there, absent or unknown.</summary>
    internal DexTrustLine? Line(LineKey key) => _lines.GetValueOrDefault(key);

    private static Dictionary<string, DexAccount> Index(IReadOnlyList<DexAccount> accounts)
        => accounts.ToDictionary(account => account.Address, StringComparer.Ordinal);

    private static Dictionary<LineKey, DexTrustLine> Index(IReadOnlyList<DexTrustLine> lines)
        => lines.ToDictionary(line => LineKey.Of(line.Account, line.Balance.Asset.Issuer, line.Balance.Asset.Currency));

    internal MarketContext Context { get; }

    /// <summary>What the engine evaluates against.</summary>
    internal DexSnapshot Snapshot { get; }

    /// <summary>What was asked for and could not be had: the requests ran out, or it could not be read.</summary>
    internal IReadOnlyList<MarketNeed> Unknown { get; }

    internal IReadOnlyDictionary<MarketNeed, XahauLedgerEntry?> Entries => _entries;

    internal IReadOnlyDictionary<MarketNeed, LoadedBook> Books => _books;

    /// <summary>
    /// Whether the thing is known: an object that is there or proven absent; a book of which the first offers were
    /// read; the end of a book that was read whole.
    /// </summary>
    internal bool IsKnown(MarketNeed need) => need.Kind switch
    {
        MarketNeedKind.Book => _books.ContainsKey(need),
        MarketNeedKind.EndOfBook => _books.TryGetValue(need with { Kind = MarketNeedKind.Book }, out LoadedBook? book)
            && book.Part.IsWhole,
        _ => _entries.ContainsKey(need),
    };

    /// <summary>The object of a need that names one.</summary>
    /// <exception cref="ArgumentException">The need is one of a book: see <see cref="Book"/>.</exception>
    internal Loaded<T> Find<T>(MarketNeed need)
        where T : XahauLedgerEntry
    {
        if (need.Kind is MarketNeedKind.Book or MarketNeedKind.EndOfBook)
            throw new ArgumentException("A book is no object of the ledger.", nameof(need));
        return _entries.TryGetValue(need, out XahauLedgerEntry? entry)
            ? new Loaded<T>(true, (T?)entry)
            : new Loaded<T>(false, null);
    }

    /// <summary>What was read of the book of a <c>Book</c> or <c>EndOfBook</c> need; null when nothing was.</summary>
    internal BookPart? Book(MarketNeed need)
        => _books.GetValueOrDefault(need with { Kind = MarketNeedKind.Book })?.Part;

    /// <summary>Whether <c>OfferID</c> names an object that is no offer.</summary>
    internal bool IsForeignOffer(string offerId)
        => _entries.GetValueOrDefault(MarketNeed.OfferToCancel(offerId)) is { } entry and not OfferEntry;

    /// <summary>See <see cref="XahauMarket.BalanceOf"/>. Read from the snapshot, which is what a quote goes by.</summary>
    /// <exception cref="ArgumentException">The text is no address.</exception>
    internal XahauAmount? BalanceOf(string account, XahauIssue asset)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(asset);
        string address = EngineOrders.Classic(account).Address;
        if (!XrplCodec.IsValidClassicAddress(address))
            throw new ArgumentException("This is not the address of an account.", nameof(account));
        account = address;

        bool accountThere = _accounts.TryGetValue(account, out DexAccount? root);
        bool accountAbsent = !accountThere && Snapshot.Knowledge.IsAbsent(account);
        if (asset.IsNative)
        {
            if (accountThere)
                return XahauAmount.Native(checked((long)root!.Balance));
            return accountAbsent ? XahauAmount.Native(0) : null;
        }

        string zero = "0";
        // An account has no line with itself, and holds nothing of its own token.
        if (account == asset.Issuer)
            return accountThere || accountAbsent ? XahauAmount.ReadToken(asset.Currency, asset.Issuer!, zero) : null;

        LineKey key = LineKey.Of(account, asset.Issuer, LedgerText.CurrencyBytes(asset.Currency));
        if (_lines.TryGetValue(key, out DexTrustLine? line))
        {
            XrplAmount balance = line.Account == account ? line.Balance : -line.Balance;
            return XahauAmount.ReadToken(asset.Currency, asset.Issuer!, balance.ToString());
        }

        return Snapshot.Knowledge.IsAbsent(key) ? XahauAmount.ReadToken(asset.Currency, asset.Issuer!, zero) : null;
    }

    private DexSnapshot Build()
    {
        uint parentCloseTime = LedgerTime.From(Context.Ledger.CloseTime, nameof(XahauMarketLedger.CloseTime))!.Value;
        List<DexAccount> accounts = new();
        List<DexTrustLine> lines = new();
        Dictionary<LineKey, XrplAmount> locks = new();
        List<string> absentAccounts = new();
        List<LineKey> absentLines = new();
        List<string> absentOffers = new();

        ILookup<string, string> preauthorized = _entries
            .Where(pair => pair.Key.Kind == MarketNeedKind.DepositPreauth && pair.Value is not null)
            .Select(pair => pair.Key.Parts())
            .ToLookup(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

        foreach ((MarketNeed need, XahauLedgerEntry? entry) in _entries.OrderBy(pair => pair.Key.Key, StringComparer.Ordinal))
        {
            switch (need.Kind)
            {
                case MarketNeedKind.Account when entry is AccountRootEntry root:
                    accounts.Add(Account(need.Key, root, preauthorized[need.Key].ToList()));
                    break;
                case MarketNeedKind.Account:
                    absentAccounts.Add(need.Key);
                    break;
                case MarketNeedKind.Line:
                    string[] parts = need.Parts();
                    LineKey key = LineKey.Of(parts[0], parts[1], parts[2]);
                    if (entry is RippleStateEntry state)
                    {
                        (DexTrustLine line, XrplAmount? locked) = Line(key, state);
                        lines.Add(line);
                        if (locked is { IsZero: false } held)
                            locks.Add(key, held);
                    }
                    else
                    {
                        absentLines.Add(key);
                    }
                    break;
                case MarketNeedKind.OfferToCancel when entry is null:
                    absentOffers.Add(need.Key);
                    break;
            }
        }

        List<DexOffer> offers = new();
        List<DexBook> read = new();
        List<DexBook> partial = new();
        HashSet<string> listed = new(StringComparer.OrdinalIgnoreCase);
        foreach ((MarketNeed need, LoadedBook book) in _books.OrderBy(pair => pair.Key.Key, StringComparer.Ordinal))
        {
            (XahauIssue pays, XahauIssue gets) = need.Assets();
            EngineCurrency currency = new();
            foreach (LoadedOffer offer in book.Part.Offers)
            {
                if (listed.Add(offer.Id))
                    offers.Add(Offer(offer, enteredLater: false));
            }

            read.Add(new DexBook { TakerPays = currency.In(pays), TakerGets = currency.In(gets) });
            if (!book.Part.IsWhole)
            {
                // Always said: left to be worked out, it would come from whatever is listed for the book.
                partial.Add(new DexBook
                {
                    TakerPays = currency.In(pays),
                    TakerGets = currency.In(gets),
                    WorstReadQuality = XrplQuality.FromBookDirectory(book.Part.Offers[^1].BookDirectory),
                });
            }
        }

        foreach ((MarketNeed need, XahauLedgerEntry? entry) in _entries)
        {
            // An offer that was not read from its book stands behind the unread offers of its price.
            if (need.Kind == MarketNeedKind.OfferToCancel && entry is OfferEntry named && listed.Add(need.Key))
            {
                offers.Add(Offer(
                    new LoadedOffer(
                        need.Key, named.Account!, named.TakerPays!, named.TakerGets!, named.BookDirectory!, 0, named.Expiration,
                        LoadedOffer.SizeOf(named.Remarks)),
                    enteredLater: true));
            }
        }

        DexKnowledge knowledge = new(absentAccounts, absentLines, absentOffers);
        return new DexSnapshot(
            locks,
            Context.Rules.NewAccountSequence(parentCloseTime, Context.Ledger.Index + 1),
            knowledge)
        {
            ParentCloseTime = parentCloseTime,
            LedgerSequence = Context.Ledger.Index,
            ReserveBase = Context.ReserveBase,
            ReserveIncrement = Context.ReserveIncrement,
            Accounts = accounts,
            TrustLines = lines,
            Offers = offers,
            ReadBooks = read,
            PartialBooks = partial,
        };
    }

    private static DexAccount Account(string address, AccountRootEntry root, IReadOnlyList<string> preauthorized)
    {
        AccountRootFlags flags = root.EntryFlags ?? AccountRootFlags.None;
        root.Balance!.TryGetDrops(out long drops);
        return new DexAccount
        {
            Address = address,
            Balance = checked((ulong)drops),
            OwnerCount = root.OwnerCount ?? 0,
            Sequence = root.Sequence!.Value,
            DefaultRipple = flags.HasFlag(AccountRootFlags.DefaultRipple),
            DisallowIncomingTrustline = flags.HasFlag(AccountRootFlags.DisallowIncomingTrustline),
            TransferRate = root.TransferRate ?? 0,
            TickSize = root.TickSize ?? 0,
            GlobalFreeze = flags.HasFlag(AccountRootFlags.GlobalFreeze),
            RequireAuth = flags.HasFlag(AccountRootFlags.RequireAuth),
            RequireDestinationTag = flags.HasFlag(AccountRootFlags.RequireDestTag),
            DepositAuth = flags.HasFlag(AccountRootFlags.DepositAuth),
            DepositPreauthorized = preauthorized,
        };
    }

    // The line as its first account by the text of the address sees it, which is what the key of a lock goes by.
    // What the ledger writes as positive is held, and locked, by the low account: the one with the smaller id, which
    // is the issuer of LowLimit.
    private static (DexTrustLine Line, XrplAmount? Locked) Line(LineKey key, RippleStateEntry entry)
    {
        IssuedCurrency asset = new() { Currency = key.Currency, Issuer = key.Second };
        bool firstIsLow = entry.LowLimit!.Issuer == key.First;
        XrplAmount Value(XahauAmount amount) => XrplAmount.Parse(asset, amount.Value);
        XrplAmount FromFirst(XahauAmount amount) => firstIsLow ? Value(amount) : -Value(amount);

        RippleStateFlags flags = entry.EntryFlags ?? RippleStateFlags.None;
        bool First(RippleStateFlags low, RippleStateFlags high) => flags.HasFlag(firstIsLow ? low : high);
        bool Second(RippleStateFlags low, RippleStateFlags high) => flags.HasFlag(firstIsLow ? high : low);

        DexTrustLine line = new()
        {
            Account = key.First,
            Balance = FromFirst(entry.Balance!),
            Limit = Value(firstIsLow ? entry.LowLimit : entry.HighLimit!),
            PeerLimit = Value(firstIsLow ? entry.HighLimit! : entry.LowLimit),
            QualityIn = (firstIsLow ? entry.LowQualityIn : entry.HighQualityIn) ?? 0,
            QualityOut = (firstIsLow ? entry.LowQualityOut : entry.HighQualityOut) ?? 0,
            PeerQualityIn = (firstIsLow ? entry.HighQualityIn : entry.LowQualityIn) ?? 0,
            PeerQualityOut = (firstIsLow ? entry.HighQualityOut : entry.LowQualityOut) ?? 0,
            NoRipple = First(RippleStateFlags.LowNoRipple, RippleStateFlags.HighNoRipple),
            PeerNoRipple = Second(RippleStateFlags.LowNoRipple, RippleStateFlags.HighNoRipple),
            FrozenByAccount = First(RippleStateFlags.LowFreeze, RippleStateFlags.HighFreeze),
            Frozen = Second(RippleStateFlags.LowFreeze, RippleStateFlags.HighFreeze),
            DeepFrozen = flags.HasFlag(RippleStateFlags.LowDeepFreeze) || flags.HasFlag(RippleStateFlags.HighDeepFreeze),
            Authorized = First(RippleStateFlags.LowAuth, RippleStateFlags.HighAuth),
            PeerAuthorized = Second(RippleStateFlags.LowAuth, RippleStateFlags.HighAuth),
            Reserve = First(RippleStateFlags.LowReserve, RippleStateFlags.HighReserve),
            PeerReserve = Second(RippleStateFlags.LowReserve, RippleStateFlags.HighReserve),
        };
        return (line, entry.LockedBalance is { } locked ? FromFirst(locked) : null);
    }

    private static DexOffer Offer(LoadedOffer offer, bool enteredLater)
    {
        EngineCurrency currency = new();
        return new DexOffer
        {
            Index = offer.Id.ToUpperInvariant(),
            Account = offer.Owner,
            TakerPays = currency.In(offer.TakerPays),
            TakerGets = currency.In(offer.TakerGets),
            Quality = XrplQuality.FromBookDirectory(offer.BookDirectory),
            Expiration = offer.Expiration,
            EnteredLater = enteredLater,
        };
    }

    /// <summary>The state as JSON, for comparing it with a node and for keeping it as a sample.</summary>
    internal JsonObject ToJson()
    {
        static JsonNode Number(ulong value) => JsonValue.Create(value);
        static JsonNode? Text(object? value) => value is null ? null : JsonValue.Create(value.ToString());
        static JsonArray List(IEnumerable<JsonNode?> items) => new(items.ToArray());

        return new JsonObject
        {
            ["ledger"] = new JsonObject
            {
                ["index"] = Context.Ledger.Index,
                ["hash"] = Context.Ledger.Hash,
                ["parent_close_time"] = Snapshot.ParentCloseTime,
            },
            ["reserve_base"] = Number(Snapshot.ReserveBase),
            ["reserve_increment"] = Number(Snapshot.ReserveIncrement),
            ["new_account_sequence"] = Snapshot.NewAccountSequence,
            ["accounts"] = List(Snapshot.Accounts.Select(account => (JsonNode)new JsonObject
            {
                ["account"] = account.Address,
                ["balance"] = Number(account.Balance),
                ["owner_count"] = account.OwnerCount,
                ["sequence"] = account.Sequence,
                ["default_ripple"] = account.DefaultRipple,
                ["disallow_incoming_trustline"] = account.DisallowIncomingTrustline,
                ["transfer_rate"] = account.TransferRate,
                ["tick_size"] = account.TickSize,
                ["global_freeze"] = account.GlobalFreeze,
                ["require_auth"] = account.RequireAuth,
                ["require_destination_tag"] = account.RequireDestinationTag,
                ["deposit_auth"] = account.DepositAuth,
                ["deposit_preauthorized"] = List(account.DepositPreauthorized.Select(Text)),
            })),
            ["lines"] = List(Snapshot.TrustLines.Select(line => (JsonNode)new JsonObject
            {
                ["account"] = line.Account,
                ["peer"] = line.Balance.Asset.Issuer,
                ["currency"] = line.Balance.Asset.Currency,
                ["balance"] = Text(line.Balance),
                ["limit"] = Text(line.Limit),
                ["peer_limit"] = Text(line.PeerLimit),
                ["quality_in"] = line.QualityIn,
                ["quality_out"] = line.QualityOut,
                ["peer_quality_in"] = line.PeerQualityIn,
                ["peer_quality_out"] = line.PeerQualityOut,
                ["no_ripple"] = line.NoRipple,
                ["peer_no_ripple"] = line.PeerNoRipple,
                ["frozen_by_account"] = line.FrozenByAccount,
                ["frozen_by_peer"] = line.Frozen,
                ["deep_frozen"] = line.DeepFrozen,
                ["authorized"] = line.Authorized,
                ["peer_authorized"] = line.PeerAuthorized,
                ["reserve"] = line.Reserve,
                ["peer_reserve"] = line.PeerReserve,
                ["locked"] = Snapshot.Locks.TryGetValue(
                    LineKey.Of(line.Account, line.Balance.Asset.Issuer, line.Balance.Asset.Currency), out XrplAmount locked)
                    ? Text(locked)
                    : null,
            })),
            ["offers"] = List(Snapshot.Offers.Select(offer => (JsonNode)new JsonObject
            {
                ["index"] = offer.Index,
                ["account"] = offer.Account,
                ["taker_pays"] = Text(offer.TakerPays),
                ["taker_gets"] = Text(offer.TakerGets),
                ["quality"] = offer.Quality.Value.ToString("X16", CultureInfo.InvariantCulture),
                ["expiration"] = offer.Expiration,
                ["entered_later"] = offer.EnteredLater,
            })),
            ["books"] = List(_books.OrderBy(pair => pair.Key.Key, StringComparer.Ordinal).Select(pair => (JsonNode)new JsonObject
            {
                ["book"] = pair.Key.Key,
                ["whole"] = pair.Value.Part.IsWhole,
                ["offers"] = List(pair.Value.Part.Offers.Select(offer => Text(offer.Id))),
            })),
            ["absent"] = List(_entries.Where(pair => pair.Value is null)
                .Select(pair => $"{pair.Key.Kind} {pair.Key.Key}")
                .Order(StringComparer.Ordinal)
                .Select(Text)),
            ["unknown"] = List(Unknown.Select(need => $"{need.Kind} {need.Key}").Order(StringComparer.Ordinal).Select(Text)),
        };
    }
}
