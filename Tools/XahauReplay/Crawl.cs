using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

namespace XahauReplayTool;

/// <summary>
/// Reads the history of accounts that trade: it begins with the issuers of the largest books at the start ledger, and
/// goes on with the accounts that what it reads names most.
/// </summary>
internal static class Crawl
{
    /// <summary>Where the history begins by default: the first ledger with every amendment of the offers of today.</summary>
    internal const uint Start = 23_980_101;

    private const int PagesOfAnAccount = 3;

    /// <summary>The ledgers from the start on whose offers say which books there are.</summary>
    private const uint SeedLedgers = 200;

    private const int SeedBooks = 30;
    private const int LargestBooks = 10;

    /// <param name="store">What keeps the answers; a crawl that is run again goes on from them.</param>
    /// <param name="from">The oldest ledger of a history.</param>
    /// <param name="accounts">The accounts to begin with; empty for the issuers of the largest books.</param>
    /// <param name="pages">The most pages of histories in all.</param>
    /// <param name="log">Told how far the crawl is.</param>
    /// <param name="token">Ends the crawl early.</param>
    /// <param name="each">The most pages of each of <paramref name="accounts"/>, and then nothing but them is read; 0 for three
    /// pages of an account and those that the histories name.</param>
    internal static async Task RunAsync(
        AnswerStore store, uint from, IReadOnlyList<string> accounts, int pages, Action<string> log, CancellationToken token,
        int each = 0)
    {
        if (each > 0 && accounts.Count == 0)
            throw new ArgumentException("Name the accounts whose histories are read further.", nameof(accounts));

        // The newest ledger of the first crawl stays the newest of this store: the pages of a history keep fitting.
        uint to = (await StoreClient.Create(store, "crawl").Request<LedgerResponse>(
            new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, token).ConfigureAwait(false)).Result.LedgerIndex
            ?? throw new InvalidOperationException("The node names no validated ledger.");
        store.Flush();

        Dictionary<string, int> score = new(StringComparer.Ordinal);
        Dictionary<string, int> read = new(StringComparer.Ordinal);
        Dictionary<string, JsonElement> markers = new(StringComparer.Ordinal);
        HashSet<string> ended = new(StringComparer.Ordinal);
        void Score(string account, int by) => score[account] = score.GetValueOrDefault(account) + by;

        IReadOnlyList<string> seeds = accounts.Count > 0
            ? accounts
            : await IssuersAsync(store, from, log, token).ConfigureAwait(false);
        if (seeds.Count == 0)
        {
            throw new InvalidOperationException(
                $"No offer changed in the {SeedLedgers} ledgers from {from} on: name accounts with --account.");
        }
        foreach (string seed in seeds)
            Score(seed, 1000);

        int candidates = 0;
        for (int page = 0; page < pages; page++)
        {
            token.ThrowIfCancellationRequested();
            string? account = score.Keys
                .Where(one => !ended.Contains(one) && (each == 0 || accounts.Contains(one))
                    && read.GetValueOrDefault(one) < (each == 0 ? PagesOfAnAccount : each))
                .OrderByDescending(one => (double)score[one] / (1 + 4 * read.GetValueOrDefault(one)))
                .ThenBy(one => one, StringComparer.Ordinal)
                .FirstOrDefault();
            if (account is null)
                break;

            AccountTransactionsRequest request = new()
            {
                Account = account,
                LedgerIndexMin = from,
                LedgerIndexMax = to,
                Limit = 200,
                Forward = false,
            };
            if (markers.TryGetValue(account, out JsonElement marker))
                request.Marker = marker;
            read[account] = read.GetValueOrDefault(account) + 1;
            AccountTransactionsResponse answer;
            try
            {
                answer = (await StoreClient.Create(store, Pick.History + account)
                    .Request<AccountTransactionsResponse>(request, token).ConfigureAwait(false)).Result;
            }
            catch (XahauNodeException error)
            {
                log($"{account}: {error.Error}");
                ended.Add(account);
                continue;
            }

            if (answer.Marker is { ValueKind: not JsonValueKind.Null } next)
                markers[account] = next;
            else
                ended.Add(account);

            foreach (XahauTransactionResponse transaction in answer.Transactions ?? [])
            {
                if (Classes.Of(transaction).Count == 0)
                    continue;
                candidates++;
                Score(transaction.Account!, 1);
                foreach ((string owner, XahauAmount pays, XahauAmount gets) in Offers(transaction))
                {
                    Score(owner, 1);
                    foreach (XahauAmount side in new[] { pays, gets })
                    {
                        if (side.Issuer is { } issuer && !read.ContainsKey(issuer))
                            Score(issuer, 5);
                    }
                }
            }
            store.Flush();
            log($"page {page + 1} of {pages}: {account}, {candidates} candidates so far");
        }
    }

    // The issuers of the books that hold the most offers at the start ledger, of those that are traded around it.
    private static async Task<IReadOnlyList<string>> IssuersAsync(
        AnswerStore store, uint from, Action<string> log, CancellationToken token)
    {
        Dictionary<(string Pays, string Gets), (int Count, XahauIssue TakerPays, XahauIssue TakerGets)> books = new();
        for (uint index = from; index < from + SeedLedgers; index++)
        {
            LedgerResponse ledger = (await StoreClient.Create(store, Replay.Scope(index)).Request<LedgerResponse>(
                new LedgerRequest { Ledger = XahauLedgerSpecifier.Index(index), Transactions = true, Expand = true }, token)
                .ConfigureAwait(false)).Result;
            foreach (XahauTransactionResponse transaction in ledger.Ledger?.Transactions ?? [])
            {
                foreach ((string _, XahauAmount pays, XahauAmount gets) in Offers(transaction))
                {
                    (string, string) key = (Name(pays), Name(gets));
                    books[key] = (books.GetValueOrDefault(key).Count + 1, Issue(pays), Issue(gets));
                }
            }
            store.Flush();
        }

        List<(int Size, XahauIssue TakerPays, XahauIssue TakerGets)> sized = new();
        foreach ((int _, XahauIssue pays, XahauIssue gets) in books.OrderByDescending(book => book.Value.Count)
            .ThenBy(book => book.Key.Pays, StringComparer.Ordinal)
            .ThenBy(book => book.Key.Gets, StringComparer.Ordinal)
            .Take(SeedBooks).Select(book => book.Value))
        {
            BookOffersResponse answer = (await StoreClient.Create(store, Replay.Scope(from)).Request<BookOffersResponse>(
                new BookOffersRequest
                {
                    TakerPays = pays,
                    TakerGets = gets,
                    Limit = 100,
                    Ledger = XahauLedgerSpecifier.Index(from),
                },
                token).ConfigureAwait(false)).Result;
            sized.Add((answer.Offers?.Count ?? 0, pays, gets));
        }
        store.Flush();

        // A book is read to 100 offers, so those that have more are of one size, and stay in the order of their trade.
        List<string> issuers = sized.OrderByDescending(book => book.Size)
            .Take(LargestBooks)
            .SelectMany(book => new[] { book.TakerPays.Issuer, book.TakerGets.Issuer })
            .OfType<string>()
            .Distinct()
            .ToList();
        log($"{books.Count} books around ledger {from}; issuers of the largest: {string.Join(' ', issuers)}");
        return issuers;

        static string Name(XahauAmount amount) => amount.IsNative ? "XAH" : $"{amount.Currency}.{amount.Issuer}";

        static XahauIssue Issue(XahauAmount amount)
            => amount.IsNative ? XahauIssue.Native : XahauIssue.Read(amount.Currency, amount.Issuer!);
    }

    // The offers that a transaction made, changed or removed.
    private static IEnumerable<(string Owner, XahauAmount Pays, XahauAmount Gets)> Offers(XahauTransactionResponse transaction)
    {
        foreach (AffectedNode node in transaction.Meta?.AffectedNodes ?? [])
        {
            JsonElement? fields = node.Kind == AffectedNodeKind.Created ? node.NewFields?.Json : node.FinalFields?.Json;
            if (node.LedgerEntryTypeName == "Offer" && fields is { } offer
                && offer.TryGetProperty("Account", out JsonElement owner)
                && offer.TryGetProperty("TakerPays", out JsonElement pays)
                && offer.TryGetProperty("TakerGets", out JsonElement gets))
            {
                yield return (owner.GetString()!, Amount(pays), Amount(gets));
            }
        }

        static XahauAmount Amount(JsonElement value)
            => value.Deserialize<XahauAmount>(Xahau.Json.XahauJsonOptions.Default)!;
    }
}
