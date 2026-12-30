using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Utils;

using Xrpl.Amounts;

namespace Xahau.Quotes.Loading;

/// <summary>A validated ledger of a node, read by its hash: everything it gives is of that ledger.</summary>
internal interface ILedgerReader
{
    XahauMarketLedger Ledger { get; }

    /// <summary>One object of the ledger, named by its id; null when the ledger is proven not to have it.</summary>
    /// <exception cref="RequestLimitException">No request is left: the object is unknown.</exception>
    Task<T?> EntryAsync<T>(XahauLedgerEntrySelector selector, CancellationToken token)
        where T : XahauLedgerEntry;

    /// <summary>The first offers of a book, at most <paramref name="depth"/>, in the order of the ledger.</summary>
    /// <remarks>
    /// The book is whole only when the ledger shows that no directory holds another offer of it. When the requests run
    /// out while the book is read, what was read so far is given, and the book is not whole.
    /// </remarks>
    /// <param name="takerPays">What the offers ask for.</param>
    /// <param name="takerGets">What the offers give.</param>
    /// <param name="depth">The most offers.</param>
    /// <param name="known">What was read of this book at this ledger before, to go on from; null for nothing.</param>
    /// <param name="token">Ends the call early.</param>
    /// <exception cref="RequestLimitException">No request is left: nothing of the book is known.</exception>
    Task<BookPart> BookAsync(
        XahauIssue takerPays, XahauIssue takerGets, int depth, BookPart? known, CancellationToken token);
}

/// <summary>The offers of a book from its first one on.</summary>
/// <param name="Offers">In the order of the ledger.</param>
/// <param name="IsWhole">Whether the book is known to have no other offer.</param>
internal sealed record BookPart(IReadOnlyList<LoadedOffer> Offers, bool IsWhole);

/// <summary>An offer of the ledger, as it stands: nothing of what the node says about its funds.</summary>
/// <remarks>
/// <c>Page</c> is the page of its directory that lists it. <c>RemarkBytes</c> is what its notes take in the metadata of a
/// transaction that changes it.
/// </remarks>
internal sealed record LoadedOffer(
    string Id,
    string Owner,
    XahauAmount TakerPays,
    XahauAmount TakerGets,
    string BookDirectory,
    ulong Page,
    uint? Expiration,
    long RemarkBytes = 0)
{
    // A name and a value of up to 256 bytes each, and the headers of the two and of the object around them.
    internal static long SizeOf(IReadOnlyList<Remark>? remarks)
        => remarks?.Sum(remark => (long)((remark.RemarkName?.Length ?? 0) + (remark.RemarkValue?.Length ?? 0)) / 2 + 8) ?? 0;
}

/// <summary>The requests that the caller allowed are used up.</summary>
internal sealed class RequestLimitException : Exception
{
    internal RequestLimitException()
        : base("The requests that were allowed for the market are used up.")
    {
    }
}

/// <summary>
/// <see cref="ILedgerReader"/> over a client. It counts the requests, keeps no more of them open than allowed and
/// takes no answer that is about another ledger or object.
/// </summary>
internal sealed class LedgerReader : ILedgerReader
{
    /// <summary>The most offers <c>book_offers</c> gives (<c>Tuning.h:49</c>).</summary>
    private const int BookPage = 100;

    /// <summary>The entries asked of one page of <c>ledger_data</c> while the directories of a book are walked.</summary>
    private const uint DirectoryPageSize = 32;

    /// <summary>The hex digits that the directories of one book share; the rest is the price (<c>Indexes.cpp:114-129</c>).</summary>
    private const int BookPrefix = 48;

    private const string BookOffersCommand = "book_offers";
    private const string LedgerDataCommand = "ledger_data";
    private const string LedgerEntryCommand = "ledger_entry";
    private const string PathFindCommand = "ripple_path_find";

    private readonly IXahauClient _client;
    private readonly SemaphoreSlim _gate;
    private int _left;

    private LedgerReader(IXahauClient client, XahauMarketOptions options)
    {
        _client = client;
        _gate = new SemaphoreSlim(options.MaxParallelRequests);
        _left = options.MaxRequests;
    }

    public XahauMarketLedger Ledger { get; private set; } = null!;

    /// <summary>Resolves the ledger of the options, the last validated one by default, to its hash.</summary>
    internal static async Task<LedgerReader> OpenAsync(IXahauClient client, XahauMarketOptions options, CancellationToken token)
    {
        LedgerReader reader = new(client, options);
        XahauLedgerSpecifier asked = options.Ledger ?? XahauLedgerSpecifier.Validated;
        LedgerResponse answer = await reader
            .SendAsync<LedgerResponse>(new LedgerRequest { Ledger = asked }, token)
            .ConfigureAwait(false);

        XahauLedgerHeader? header = answer.Ledger;
        string? hash = answer.LedgerHash ?? header?.LedgerHash;
        uint? index = answer.LedgerIndex ?? header?.LedgerIndex;
        if (answer.Validated != true)
            throw Refused("The ledger is not validated.", "ledger");
        if (header?.CloseTime is not { } closeTime || hash is null || index is not { } sequence)
            throw Refused("The answer has no hash, index or close time of the ledger.", "ledger");
        if ((asked.LedgerIndex is { } wanted && wanted != sequence)
            || (asked.LedgerHash is { } wantedHash && !SameId(wantedHash, hash))
            || (header.LedgerHash is { } inHeader && !SameId(inHeader, hash))
            || (header.LedgerIndex is { } indexInHeader && indexInHeader != sequence))
        {
            throw Refused("The answer is about another ledger.", "ledger");
        }

        reader.Ledger = new XahauMarketLedger(sequence, hash, LedgerTime.Read(closeTime)!.Value);
        return reader;
    }

    /// <summary>The ways that <c>ripple_path_find</c> finds in the ledger: the paths of each.</summary>
    /// <remarks>
    /// An answer for a named ledger says which it is about (<c>RipplePathFind.cpp:160-171</c>). A way that cannot be
    /// read ends the call: the list would be shorter than the node's.
    /// </remarks>
    /// <exception cref="RequestLimitException">No request is left.</exception>
    internal async Task<IReadOnlyList<IReadOnlyList<IReadOnlyList<XahauPathStep>>>> PathsAsync(
        RipplePathFindRequest request, CancellationToken token)
    {
        request.Ledger = At();
        RipplePathFindResponse answer = await SendAsync<RipplePathFindResponse>(request, token).ConfigureAwait(false);
        Require(answer.LedgerHash, answer.LedgerIndex, answer.Validated, PathFindCommand);
        if (answer.SourceAccount != request.SourceAccount || answer.DestinationAccount != request.DestinationAccount)
            throw Refused("The answer is about a payment of other accounts.", PathFindCommand);
        if (answer.Alternatives is not { } alternatives)
            throw Refused("The answer has no list of ways.", PathFindCommand);

        return alternatives
            .Select(way => way is { DecodeError: null, PathsComputed: { } paths }
                ? paths
                : throw Refused($"A way of the answer cannot be read. {way.DecodeError}", PathFindCommand))
            .ToList();
    }

    public async Task<T?> EntryAsync<T>(XahauLedgerEntrySelector selector, CancellationToken token)
        where T : XahauLedgerEntry
    {
        // Every object is named by its id, so that an answer about another one is seen.
        if (selector.Name != "index")
            throw new ArgumentException("The reader takes objects named by their id.", nameof(selector));
        string id = selector.Value().GetValue<string>();

        LedgerEntryResponse answer;
        try
        {
            answer = await SendAsync<LedgerEntryResponse>(
                new LedgerEntryRequest { Selector = selector, Ledger = At() }, token).ConfigureAwait(false);
        }
        catch (XahauNodeException error) when (error.Error == "entryNotFound")
        {
            RequireAbsence(error, id);
            return null;
        }

        Require(answer, LedgerEntryCommand);
        if (answer.Index is null || !SameId(answer.Index, id))
            throw Refused($"The answer is about another object than {id}.", LedgerEntryCommand);
        return answer.Entry is T entry && !IsUnreadable(answer.Entry)
            ? entry
            : throw Refused($"The object {id} is not what was asked for, or cannot be read.", LedgerEntryCommand);
    }

    public async Task<BookPart> BookAsync(
        XahauIssue takerPays, XahauIssue takerGets, int depth, BookPart? known, CancellationToken token)
    {
        Book book = new(takerPays, takerGets);
        uint firstPage = DirectoryPageSize;

        // Past what book_offers gives, the offers that are there already are not read one by one again.
        if (known is not { Offers.Count: >= BookPage })
        {
            int limit = Math.Min(depth, BookPage);
            BookOffersResponse answer = await SendAsync<BookOffersResponse>(
                new BookOffersRequest { TakerPays = takerPays, TakerGets = takerGets, Limit = (uint)limit, Ledger = At() },
                token).ConfigureAwait(false);
            Require(answer, BookOffersCommand);
            if (answer.Offers is not { } listed || listed.Count > limit)
                throw Refused("The answer is no list of at most as many offers as asked.", BookOffersCommand);

            foreach (BookOffer offer in listed)
            {
                if (offer.DecodeError is not null || offer.LedgerEntryType != "Offer" || offer.Index is null
                    || offer.Account is null || offer.TakerPays is null || offer.TakerGets is null || offer.BookDirectory is null)
                {
                    throw Refused("An offer of the book is not in the form of an offer.", BookOffersCommand);
                }
                book.Add(
                    new LoadedOffer(
                        offer.Index, offer.Account, offer.TakerPays, offer.TakerGets, offer.BookDirectory,
                        offer.BookNode ?? 0, offer.Expiration, LoadedOffer.SizeOf(offer.Remarks)),
                    BookOffersCommand);
            }

            if (listed.Count == limit && depth <= BookPage)
                return new BookPart(book.Offers, false);

            // Fewer than asked says nothing: an answer has no limit and no marker (BookOffers.cpp:181-201), and a server
            // between the node and here may give fewer. The directories say where the book ends; one object or two of
            // the ledger are enough when it ends here.
            if (listed.Count < limit)
                firstPage = listed.Count == 0 ? 1u : 2u;
        }

        if (known is not null && known.Offers.Count > book.Offers.Count)
        {
            book = new(takerPays, takerGets);
            foreach (LoadedOffer offer in known.Offers)
                book.Add(offer, BookOffersCommand);
            firstPage = DirectoryPageSize;
        }

        bool whole;
        try
        {
            whole = await ReadOnAsync(book, firstPage, depth, token).ConfigureAwait(false);
        }
        catch (RequestLimitException)
        {
            whole = false;
        }

        return new BookPart(book.Offers, whole);
    }

    /// <summary>
    /// Reads what follows the last offer of <paramref name="book"/>, or the whole of a book that has none yet: the rest
    /// of its page, the later pages of its directory, and the directories of worse prices.
    /// </summary>
    /// <param name="book">What is there.</param>
    /// <param name="firstPage">How many objects the first page of <c>ledger_data</c> is asked for.</param>
    /// <param name="depth">The most offers.</param>
    /// <param name="token">Ends the call early.</param>
    /// <returns>True at the end of the book; false when it has more offers than <paramref name="depth"/>.</returns>
    private async Task<bool> ReadOnAsync(Book book, uint firstPage, int depth, CancellationToken token)
    {
        LoadedOffer? last = book.Offers.Count > 0 ? book.Offers[^1] : null;
        // The directory of the last offer, until it is met.
        string? resume = last?.BookDirectory.ToUpperInvariant();

        // ledger_data gives the objects after the marker in the order of their ids (LedgerData.cpp:103), and the
        // directories of a book share the start of theirs, so from just before one the next are those of worse prices.
        string previous = resume is null ? book.Prefix + new string('0', 64 - BookPrefix) : Before(resume);
        JsonElement? marker = JsonSerializer.SerializeToElement(previous);
        uint size = firstPage;
        while (marker is { } from)
        {
            string start = previous;
            LedgerDataResponse answer = await SendAsync<LedgerDataResponse>(
                new LedgerDataRequest { Ledger = At(), Marker = from, Limit = size, Binary = false },
                token).ConfigureAwait(false);
            size = DirectoryPageSize;
            Require(answer, LedgerDataCommand);
            if (answer.State is not { } state)
                throw Refused("The answer has no list of objects.", LedgerDataCommand);

            foreach (XahauLedgerEntry entry in state)
            {
                string id = entry.Id?.ToUpperInvariant() ?? throw Refused("An object has no id.", LedgerDataCommand);
                if (string.CompareOrdinal(id, previous) <= 0)
                    throw Refused("The objects are not in the order of their ids.", LedgerDataCommand);
                previous = id;
                if (!id.StartsWith(book.Prefix, StringComparison.OrdinalIgnoreCase))
                    return Ended(resume);

                // Nothing but the directories of the book has an id that begins so.
                if (entry is not DirectoryNodeEntry directory || directory.RootIndex is not { } rootOf || !SameId(rootOf, id))
                    throw Refused($"The object {id} is not a directory of the book.", LedgerDataCommand);

                IReadOnlyList<string> listed = Listed(directory);
                if (resume is null)
                {
                    if (!await DirectoryAsync(book, id, directory, listed, 0, depth, token).ConfigureAwait(false))
                        return false;
                }
                else
                {
                    if (id != resume)
                        throw Refused("The directory of the last offer is not there.", LedgerDataCommand);
                    resume = null;
                    if (!await RestAsync(book, id, directory, last!, depth, token).ConfigureAwait(false))
                        return false;
                }
            }

            JsonElement? next = answer.Marker is { ValueKind: not JsonValueKind.Null } given ? given : null;
            if (next is { } following)
            {
                // The marker is an id: behind where this page started and not before what it gave. So no walk goes back,
                // in a circle or over the same page again.
                string? to = following.ValueKind == JsonValueKind.String ? following.GetString()!.ToUpperInvariant() : null;
                if (to is not { Length: 64 } || string.CompareOrdinal(to, start) <= 0 || string.CompareOrdinal(to, previous) < 0)
                    throw Refused("The marker does not move on.", LedgerDataCommand);
                previous = to;
            }
            marker = next;
        }

        return Ended(resume);

        static bool Ended(string? missed)
            => missed is null ? true : throw Refused("The directory of the last offer is not there.", LedgerDataCommand);
    }

    /// <summary>The offers of a directory that follow <paramref name="last"/>.</summary>
    private async Task<bool> RestAsync(
        Book book, string root, DirectoryNodeEntry first, LoadedOffer last, int depth, CancellationToken token)
    {
        DirectoryNodeEntry node = last.Page == 0 ? first : await PageAsync(root, last.Page, token).ConfigureAwait(false);
        List<string> ids = Listed(node).ToList();
        int at = ids.FindIndex(id => SameId(id, last.Id));
        if (at < 0)
            throw Refused("The page of the last offer does not list it.", LedgerEntryCommand);
        return await DirectoryAsync(book, root, node, ids.GetRange(at + 1, ids.Count - at - 1), last.Page, depth, token)
            .ConfigureAwait(false);
    }

    /// <summary>The offers listed by a page of a directory and by those after it.</summary>
    /// <returns>False when there are more offers than <paramref name="depth"/>.</returns>
    private async Task<bool> DirectoryAsync(
        Book book, string root, DirectoryNodeEntry node, IReadOnlyList<string> ids, ulong page, int depth, CancellationToken token)
    {
        HashSet<ulong> seen = new() { page };
        while (true)
        {
            if (!await OffersAsync(book, root, ids, page, depth, token).ConfigureAwait(false))
                return false;
            if (node.IndexNext is not { } next || next == 0)
                return true;
            if (!seen.Add(next))
                throw Refused("The pages of a directory go in a circle.", LedgerEntryCommand);
            page = next;
            node = await PageAsync(root, page, token).ConfigureAwait(false);
            ids = Listed(node);
        }
    }

    // A page always has its list, also an empty one: the member is required (ledger_entries.macro:270).
    private static IReadOnlyList<string> Listed(DirectoryNodeEntry page)
        => page.Indexes ?? throw Refused("A page of a directory has no list of what is in it.", LedgerEntryCommand);

    // The id before one, in the order of the ids.
    private static string Before(string id)
    {
        char[] digits = id.ToCharArray();
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            if (digits[i] != '0')
            {
                digits[i] = digits[i] == 'A' ? '9' : (char)(digits[i] - 1);
                break;
            }
            digits[i] = 'F';
        }
        return new string(digits);
    }

    /// <summary>Reads the offers of one page, as far as the depth goes, and adds them in their order.</summary>
    private async Task<bool> OffersAsync(
        Book book, string root, IReadOnlyList<string> ids, ulong page, int depth, CancellationToken token)
    {
        int room = depth - book.Offers.Count;
        using CancellationTokenSource failed = CancellationTokenSource.CreateLinkedTokenSource(token);
        OfferEntry?[] entries = await Task.WhenAll(ids.Take(room).Select(async id =>
        {
            try
            {
                return await EntryAsync<OfferEntry>(XahauLedgerEntrySelector.Index(id), failed.Token).ConfigureAwait(false)
                    ?? throw Refused($"The offer {id} is listed by a directory and is not in the ledger.", LedgerEntryCommand);
            }
            catch (RequestLimitException)
            {
                return null;
            }
            catch
            {
                await failed.CancelAsync().ConfigureAwait(false);
                throw;
            }
        })).ConfigureAwait(false);

        for (int i = 0; i < entries.Length; i++)
        {
            // Only offers that follow the last one without a gap are the start of the book.
            if (entries[i] is not { } offer)
                throw new RequestLimitException();
            if (offer.Account is null || offer.TakerPays is null || offer.TakerGets is null || offer.BookDirectory is null
                || !SameId(offer.BookDirectory, root))
            {
                throw Refused($"The offer {ids[i]} is not one of the directory that lists it.", LedgerEntryCommand);
            }
            book.Add(
                new LoadedOffer(
                    ids[i], offer.Account, offer.TakerPays, offer.TakerGets, offer.BookDirectory, page, offer.Expiration,
                    LoadedOffer.SizeOf(offer.Remarks)),
                LedgerEntryCommand);
        }

        return ids.Count <= room;
    }

    private async Task<DirectoryNodeEntry> PageAsync(string root, ulong page, CancellationToken token)
    {
        string id = LedgerIds.DirectoryPage(root, page);
        return await EntryAsync<DirectoryNodeEntry>(XahauLedgerEntrySelector.Index(id), token).ConfigureAwait(false)
            ?? throw Refused($"The page {id} of a directory is not in the ledger.", LedgerEntryCommand);
    }

    // The class of the unknown stands for two things: a type that was read and has no class here, and an object that
    // could not be read, whose type is then nothing to go by.
    private static bool IsUnreadable(XahauLedgerEntry entry)
        => entry is XahauLedgerEntryUnknown unknown
            && (unknown.DecodeError is not null
                || unknown.Raw is not { ValueKind: JsonValueKind.Object } raw
                || string.IsNullOrEmpty(Text(raw, "LedgerEntryType")));

    private async Task<T> SendAsync<T>(XahauRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Taken before the wait, so that the requests that are allowed go to those that were asked for first.
        if (Interlocked.Decrement(ref _left) < 0)
            throw new RequestLimitException();

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            return (await _client.Request<T>(request, token).ConfigureAwait(false)).Result;
        }
        // The connection ends its requests so when it drops or is left for another server. Passed on, it would read as the
        // caller's own cancellation. A request that a failed one beside it has cancelled stays cancelled.
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new Xrpl.Client.Exceptions.DisconnectedException(
                "The request ended without an answer and was not cancelled: the connection was lost or moved.", error);
        }
        finally
        {
            _gate.Release();
        }
    }

    private XahauLedgerSpecifier At() => XahauLedgerSpecifier.Hash(Ledger.Hash);

    private void Require(XahauLedgerResponse answer, string command)
        => Require(answer.LedgerHash, answer.LedgerIndex, answer.Validated, command);

    private void Require(string? ledgerHash, uint? ledgerIndex, bool? validated, string command)
    {
        if (ledgerHash is null || !SameId(ledgerHash, Ledger.Hash) || (ledgerIndex is { } index && index != Ledger.Index))
            throw Refused("The answer is about another ledger, or about none that it names.", command);
        if (validated != true)
            throw Refused("The ledger of the answer is not validated.", command);
    }

    /// <summary>
    /// That an answer proves the object absent from this ledger. The node's <c>entryNotFound</c> is a new answer
    /// without the members about the ledger (<c>LedgerEntry.cpp:949</c>, <c>:961</c>): it names the ledger in the
    /// request that it repeats, and only there.
    /// </summary>
    private void RequireAbsence(XahauNodeException error, string id)
    {
        using JsonDocument document = JsonDocument.Parse(error.Answer.Utf8);
        JsonElement answer = document.RootElement;
        JsonElement request = answer.TryGetProperty("request", out JsonElement repeated) && repeated.ValueKind == JsonValueKind.Object
            ? repeated
            : default;

        string? named = Text(answer, "ledger_hash");
        string? asked = Text(request, "ledger_hash");
        if (named is null && asked is null)
            throw Refused("The answer that an object is not there names no ledger.", LedgerEntryCommand);
        if ((named is not null && !SameId(named, Ledger.Hash)) || (asked is not null && !SameId(asked, Ledger.Hash)))
            throw Refused("The answer that an object is not there is about another ledger.", LedgerEntryCommand);
        if (NamesAnotherIndex(answer) || NamesAnotherIndex(request))
            throw Refused("The answer that an object is not there is about another ledger.", LedgerEntryCommand);
        if (answer.TryGetProperty("validated", out JsonElement validated) && validated.ValueKind != JsonValueKind.True)
            throw Refused("The answer that an object is not there is about a ledger that is not validated.", LedgerEntryCommand);
        if (Text(request, "index") is not { } other || !SameId(other, id))
            throw Refused($"The answer that an object is not there is about another object than {id}.", LedgerEntryCommand);
    }

    private bool NamesAnotherIndex(JsonElement element)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty("ledger_index", out JsonElement named)
            && !(named.ValueKind == JsonValueKind.Number && named.TryGetUInt32(out uint index) && index == Ledger.Index);

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

    private static bool SameId(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static XahauMarketLoadException Refused(string message, string command) => new(message, command);

    /// <summary>The offers of a book as they are read, each checked to be one of it and in its place.</summary>
    private sealed class Book
    {
        private readonly XahauIssue _pays;
        private readonly XahauIssue _gets;
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<LoadedOffer> _offers = new();
        private ulong _quality;

        internal Book(XahauIssue pays, XahauIssue gets)
        {
            _pays = pays;
            _gets = gets;
            Prefix = LedgerIds.BookBase(pays.Currency, pays.Issuer, gets.Currency, gets.Issuer);
        }

        /// <summary>The digits that the directories of the book begin with.</summary>
        internal string Prefix { get; }

        internal IReadOnlyList<LoadedOffer> Offers => _offers;

        internal void Add(LoadedOffer offer, string command)
        {
            if (!IsOf(offer.TakerPays, _pays) || !IsOf(offer.TakerGets, _gets)
                || offer.BookDirectory.Length != 64
                || !offer.BookDirectory.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                || offer.TakerPays.IsNegative || offer.TakerGets.IsNegative)
            {
                throw Refused($"The offer {offer.Id} is of another book.", command);
            }

            ulong quality = XrplQuality.FromBookDirectory(offer.BookDirectory).Value;
            if (quality < _quality || !_ids.Add(offer.Id))
                throw Refused($"The offer {offer.Id} is not in the order of the book.", command);
            _quality = quality;
            _offers.Add(offer);
        }

        private static bool IsOf(XahauAmount amount, XahauIssue issue)
            => amount.IsNative == issue.IsNative && amount.Issuer == issue.Issuer
                && (issue.IsNative
                    || LedgerText.CurrencyBytes(amount.Currency) == LedgerText.CurrencyBytes(issue.Currency));
    }
}
