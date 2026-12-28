using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Tests;
using Xahau.Utils;
using Xahau.Wallet;

namespace XahauReplayTool;

/// <summary>How a case of a run ended.</summary>
internal static class Kinds
{
    internal const string Equal = "equal";
    internal const string Differs = "differs";
    internal const string LeftOut = "left out";

    /// <summary>The library refused to quote for another reason than one to leave a case out.</summary>
    internal const string NotQuoted = "not quoted";

    /// <summary>The case could not be run; the next run of the same plan tries it again.</summary>
    internal const string Failed = "failed";
}

/// <summary>The only reasons for which a case is left out of a run.</summary>
internal static class Reasons
{
    internal const string Emitted = "emitted by a hook";
    internal const string Touched = "touched before";
    internal const string Rules = "rules refused";
    internal const string Fields = "no class for its fields, or refused by the wallet";
    internal const string Cap = "account has 5 % of the run";
}

/// <summary>How one case of a run ended: a line of the report.</summary>
internal sealed record Outcome
{
    public required string Hash { get; init; }
    public uint Ledger { get; init; }
    public required string Kind { get; init; }
    public string? Reason { get; init; }
    public string? Detail { get; init; }
    public string? Account { get; init; }
    public string? Code { get; init; }
    public IReadOnlyList<string> Classes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Differences { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Reservations { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Uncertain { get; init; } = Array.Empty<string>();

    /// <summary>How many requests the library made for the quote, answered by the node or by the store.</summary>
    public int Requests { get; init; }

    /// <summary>The most offers of one book that the ledger shows as taken or removed.</summary>
    public int Depth { get; init; }
}

/// <summary>
/// What a load asked about, and so what its market holds: the objects, the ones it was told are not there, and the
/// books. Nothing of it comes from the transaction's metadata.
/// </summary>
internal sealed class Holdings
{
    private readonly HashSet<string> _objects = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _books = new(StringComparer.OrdinalIgnoreCase);

    internal void Hold(string id) => _objects.Add(id);

    internal void Note(XahauRequest request, JsonObject answer)
    {
        switch (request)
        {
            // Found or not: an object that is proven absent is held as much as one that is there.
            case LedgerEntryRequest entry:
                _objects.Add(entry.Selector.Value().GetValue<string>());
                break;
            case BookOffersRequest book:
                _books.Add(LedgerIds.BookBase(
                    book.TakerPays.Currency, book.TakerPays.Issuer, book.TakerGets.Currency, book.TakerGets.Issuer));
                foreach (JsonNode? offer in answer["offers"]?.AsArray() ?? new JsonArray())
                {
                    if (offer?["index"]?.GetValue<string>() is { } id)
                        _objects.Add(id);
                }
                break;
        }
    }

    /// <summary>
    /// The first of what a transaction before <paramref name="index"/> touched of the market: an object it holds or was
    /// told is absent, or a directory or new offer of one of its books. Null when none did.
    /// </summary>
    internal string? TouchedBy(IEnumerable<XahauTransactionResponse> ledger, uint index)
    {
        // The first of a ledger sees the ledger before, whatever it holds.
        if (index == 0)
            return null;
        foreach (XahauTransactionResponse transaction in ledger)
        {
            XahauTransactionMetadata meta = transaction.Meta is { DecodeError: null, TransactionIndex: not null } readable
                ? readable
                : throw new InvalidOperationException($"The metadata of {transaction.Hash} cannot be read.");
            if (meta.TransactionIndex >= index)
                continue;
            foreach (AffectedNode node in meta.AffectedNodes ?? [])
            {
                string type = node.LedgerEntryTypeName ?? "";
                if (_objects.Contains(node.LedgerIndex!))
                    return $"{type} {node.LedgerIndex} by {transaction.Hash}";

                string? directory = type switch
                {
                    "Offer" => Text(node, "BookDirectory"),
                    "DirectoryNode" => Text(node, "RootIndex") ?? node.LedgerIndex,
                    _ => null,
                };
                if (directory is { Length: 64 } && _books.Contains(directory[..48]))
                    return $"{type} {node.LedgerIndex} of a book by {transaction.Hash}";
            }
        }
        return null;
    }

    private static string? Text(AffectedNode node, string name)
    {
        foreach (JsonElement? fields in new[] { node.NewFields?.Json, node.FinalFields?.Json })
        {
            if (fields is { } given && given.TryGetProperty(name, out JsonElement value))
                return value.GetString();
        }
        return null;
    }
}

/// <summary>
/// Loads, quotes and compares the transactions of a plan, one after the other, each on the ledger before it. The
/// report is written as the run goes, so that a run can be stopped and goes on.
/// </summary>
internal static class Replay
{
    /// <summary>The offers that are read of a book at first; a quote that needs more has them read, to 400.</summary>
    internal const int BookDepth = 20;

    private const string Case = "- case `";
    private const string Predicted = "  - predicted: ";
    private const string Ended = "  - outcome: ";
    private const string Summary = "## Summary";

    private static readonly JsonSerializerOptions Lines = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // A record of a transaction refuses to be read from JSON, since a field without a class would be lost. Here
    // nothing is lost unseen: what was read is held against what was written again.
    private static readonly JsonSerializerOptions Reading = new(XahauJsonOptions.Default)
    {
        TypeInfoResolver = (XahauJsonOptions.Default.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(type =>
            {
                if (type.Kind == JsonTypeInfoKind.Object)
                    type.OnDeserializing = null;
            }),
    };

    // What a node writes around the fields of a transaction, and the signatures, which the record does not have.
    private static readonly string[] NotFields =
    {
        "hash", "meta", "metaData", "ledger_index", "ledger_hash", "date", "close_time_iso", "validated", "ctid",
        "inLedger", "status", "SigningPubKey", "TxnSignature", "Signers",
    };

    /// <summary>
    /// The offer or payment as the wallet would sign it, with every field of the one of the ledger; null, with the
    /// reason, when a field has no class in the library.
    /// </summary>
    internal static XahauTransaction? Subject(XahauTransactionResponse transaction, out string? why)
    {
        why = null;
        Type? type = transaction switch
        {
            OfferCreateResponse => typeof(OfferCreate),
            PaymentResponse => typeof(Payment),
            _ => null,
        };
        if (type is null || transaction.Raw is not { } raw)
        {
            why = "It is no offer or payment that could be read.";
            return null;
        }

        JsonObject fields = JsonObject.Create(raw)!;
        foreach (string name in NotFields)
            fields.Remove(name);
        if (fields.Remove("DeliverMax", out JsonNode? amount))
            fields["Amount"] ??= amount;

        XahauTransaction record;
        try
        {
            record = (XahauTransaction)fields.Deserialize(type, Reading)!;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException
            or ArgumentException or FormatException or OverflowException)
        {
            why = error.Message;
            return null;
        }

        JsonObject written = record.ToJson();
        string? other = fields.Select(member => member.Key).Union(written.Select(member => member.Key))
            .FirstOrDefault(name => !JsonNode.DeepEquals(Comparable(name, fields[name]), Comparable(name, written[name])));
        if (other is null)
            return record;
        why = $"The field {other} is not kept as it is by the class.";
        return null;
    }

    // A node says in each step of a path what kinds of field it has; the class does not.
    private static JsonNode? Comparable(string name, JsonNode? value)
    {
        if (name != "Paths" || value is not JsonArray paths)
            return value;
        JsonArray copy = (JsonArray)paths.DeepClone();
        foreach (JsonObject step in copy.OfType<JsonArray>().SelectMany(path => path.OfType<JsonObject>()))
        {
            step.Remove("type");
            step.Remove("type_hex");
        }
        return copy;
    }

    /// <summary>How the cases of a report ended, in the order in which they were first run.</summary>
    internal static IReadOnlyList<Outcome> Outcomes(string report)
    {
        Dictionary<string, Outcome> found = new(StringComparer.OrdinalIgnoreCase);
        List<string> order = new();
        foreach (string line in File.ReadLines(report))
        {
            if (!line.StartsWith(Ended, StringComparison.Ordinal))
                continue;
            Outcome outcome;
            try
            {
                outcome = JsonSerializer.Deserialize<Outcome>(line.AsSpan(Ended.Length), Lines)!;
            }
            catch (JsonException)
            {
                // A line that a stopped run did not finish: its case is run again.
                continue;
            }
            if (!found.ContainsKey(outcome.Hash))
                order.Add(outcome.Hash);
            found[outcome.Hash] = outcome;
        }
        return order.Select(hash => found[hash]).ToList();
    }

    /// <summary>
    /// Keeps in a folder, itself a store, what a run of the plan asks of <paramref name="store"/>, with the plan beside
    /// it. Of the ledger of a case only the transactions of the plan are kept: the earlier ones decide what is left
    /// out, which the run of the plan has decided already.
    /// </summary>
    internal static async Task SampleAsync(AnswerStore store, ReplayPlan plan, string folder, CancellationToken token)
    {
        AnswerStore sample = new(folder, null);
        HashSet<string> wanted = new(plan.Cases.Select(one => one.Hash), StringComparer.OrdinalIgnoreCase);
        string report = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        store.Used = (scope, request, answer) =>
        {
            if (answer["ledger"]?["transactions"] is JsonArray transactions)
            {
                answer = (JsonObject)answer.DeepClone();
                answer["ledger"]!["transactions"] = new JsonArray(transactions
                    .Where(one => wanted.Contains(one!["hash"]!.GetValue<string>()))
                    .Select(one => one!.DeepClone())
                    .ToArray());
            }
            sample.Keep(scope, request, answer);
        };
        try
        {
            await RunAsync(store, plan, report, token).ConfigureAwait(false);
        }
        finally
        {
            store.Used = null;
            File.Delete(report);
        }
        sample.Flush();
        File.WriteAllText(Path.Combine(folder, "plan.json"), plan.ToJson());
    }

    /// <summary>
    /// Holds the price that the library gives to a placed offer of the histories against the last 16 digits of the
    /// directory in which the ledger put it, for at most <paramref name="count"/> of them.
    /// </summary>
    internal static async Task<(int Compared, IReadOnlyList<string> Different)> QualityAsync(
        AnswerStore store, int count, CancellationToken token)
    {
        SortedDictionary<string, (XahauTransactionResponse Transaction, string Directory)> placed = new(StringComparer.Ordinal);
        foreach (string history in store.Scopes(Pick.History))
        {
            foreach (XahauTransactionResponse transaction in
                store.Read(history).SelectMany(one => Pick.Transactions(one.Answer)))
            {
                string? directory = transaction.Meta?.AffectedNodes?
                    .Where(node => node.Kind == AffectedNodeKind.Created && node.LedgerEntryTypeName == "Offer")
                    .Select(node => node.NewFields?.Json is { } made && made.TryGetProperty("BookDirectory", out JsonElement value)
                        ? value.GetString()
                        : null)
                    .FirstOrDefault(value => value is not null);
                if (directory is not null && transaction is OfferCreateResponse && transaction.Hash is { } hash)
                    placed[hash] = (transaction, directory);
            }
        }

        int compared = 0;
        List<string> different = new();
        foreach ((string hash, (XahauTransactionResponse transaction, string directory)) in placed)
        {
            if (compared >= count)
                break;
            if (transaction.LedgerIndex is not { } ledger || Subject(transaction, out _) is not OfferCreate offer)
                continue;

            LedgerResponse header = (await StoreClient.Create(store, Scope(ledger)).Request<LedgerResponse>(
                new LedgerRequest { Ledger = XahauLedgerSpecifier.Index(ledger) }, token).ConfigureAwait(false)).Result;
            XahauMarketOptions options = new()
            {
                Ledger = XahauLedgerSpecifier.Hash(header.Ledger!.ParentHash!),
                MaxParallelRequests = 1,
            };
            string quoted;
            try
            {
                (LedgerReader reader, EngineRules rules) = await RulesAsync(
                    StoreClient.Create(store, Scope(ledger - 1)), options, token).ConfigureAwait(false);
                quoted = (await QualityOfAsync(reader, rules, offer, token).ConfigureAwait(false))
                    .ToString("X16", CultureInfo.InvariantCulture);
            }
            catch (Exception error) when (error
                is XahauQuoteUnsupportedException or XahauTransactionException or InvalidOperationException)
            {
                quoted = error.Message;
            }

            compared++;
            if (!string.Equals(quoted, directory[^16..], StringComparison.OrdinalIgnoreCase))
                different.Add($"{hash} ledger {ledger}: library {quoted}, ledger {directory[^16..]}");
            store.Flush();
        }
        return (compared, different);
    }

    // A price needs the rules and the issuers, for their tick sizes, and no book: a market of those alone.
    private static async Task<ulong> QualityOfAsync(
        LedgerReader reader, EngineRules rules, OfferCreate offer, CancellationToken token)
    {
        MarketContext context = new(
            reader.Ledger, new XahauMarketRules([], []), rules, 0, 0, Array.Empty<XahauTransaction>());
        MarketState empty = new(
            context, new Dictionary<MarketNeed, XahauLedgerEntry?>(), new Dictionary<MarketNeed, LoadedBook>(), []);
        MarketNeed[] issuers = new[] { offer.TakerPays, offer.TakerGets }
            .Where(amount => !amount.IsNative)
            .Select(amount => MarketNeed.Account(amount.Issuer!))
            .Distinct()
            .ToArray();
        MarketState state = await MarketLoader.DeepenAsync(reader, empty, issuers, 1, token).ConfigureAwait(false);
        return XahauMarket.Loaded(state, XahauNetwork.Mainnet).QualityOf(offer).Value;
    }

    internal static async Task RunAsync(
        AnswerStore store, ReplayPlan plan, string report, CancellationToken token, int bookDepth = BookDepth)
    {
        Dictionary<string, Outcome> done = new(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(report))
        {
            foreach (Outcome outcome in Outcomes(report).Where(outcome => outcome.Kind != Kinds.Failed))
                done[outcome.Hash] = outcome;
            // The summary is written anew at the end.
            string text = File.ReadAllText(report);
            int at = text.IndexOf("\n" + Summary, StringComparison.Ordinal);
            string kept = at < 0 ? text : text[..(at + 1)];
            File.WriteAllText(report, kept.EndsWith('\n') ? kept : kept + "\n");
        }
        else
        {
            File.WriteAllText(report, "# Replay\n\n## Cases\n\n");
        }

        Dictionary<string, int> accounts = done.Values.Where(IsKept)
            .GroupBy(outcome => outcome.Account!)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        int cap = Pick.Cap(plan.Cases.Count);
        try
        {
            foreach (PlanCase one in plan.Cases)
            {
                if (done.ContainsKey(one.Hash))
                    continue;
                token.ThrowIfCancellationRequested();
                bool isNamed = false;
                void Write(string line)
                {
                    string name = isNamed ? "" : $"{Case}{one.Hash}` ledger {one.Ledger}\n";
                    isNamed = true;
                    File.AppendAllText(report, name + line + "\n");
                }

                Outcome outcome;
                try
                {
                    outcome = await RunOneAsync(store, one, accounts, cap, bookDepth, Write, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not (OperationCanceledException or NodeRefusedException))
                {
                    outcome = new Outcome
                    {
                        Hash = one.Hash,
                        Ledger = one.Ledger,
                        Kind = Kinds.Failed,
                        Detail = $"{error.GetType().Name}: {error.Message}",
                    };
                }
                Write(Ended + JsonSerializer.Serialize(outcome, Lines));
                done[outcome.Hash] = outcome;
                if (IsKept(outcome))
                    accounts[outcome.Account!] = accounts.GetValueOrDefault(outcome.Account!) + 1;
                store.Flush();
            }
        }
        finally
        {
            store.Flush();
        }

        File.AppendAllText(report, Summarize(Outcomes(report), plan));
    }

    private static bool IsKept(Outcome outcome) => outcome.Kind is Kinds.Equal or Kinds.Differs or Kinds.NotQuoted;

    private static async Task<Outcome> RunOneAsync(
        AnswerStore store, PlanCase one, IReadOnlyDictionary<string, int> accounts, int cap, int bookDepth,
        Action<string> write, CancellationToken token)
    {
        uint ledger = one.Ledger != 0 ? one.Ledger : await LedgerOfAsync(store, one.Hash, token).ConfigureAwait(false);
        (XahauLedgerHeader header, XahauTransactionResponse target) =
            await ReadAsync(store, ledger, one.Hash, token).ConfigureAwait(false);
        Outcome outcome = new()
        {
            Hash = one.Hash,
            Ledger = ledger,
            Kind = Kinds.LeftOut,
            Account = target.Account,
            Classes = one.Classes,
        };
        Outcome Leave(string reason, string? detail = null) => outcome with { Reason = reason, Detail = detail };

        // Where the transaction stands in its ledger says whether others came before it, and nothing else is read of
        // its metadata until the prediction is written.
        uint index = target.Meta?.TransactionIndex
            ?? throw new InvalidOperationException("The transaction has no place in its ledger.");

        if (target.IsEmitted)
            return Leave(Reasons.Emitted);
        XahauTransaction? subject = Subject(target, out string? why);
        if (subject is null)
            return Leave(Reasons.Fields, why);
        try
        {
            XahauMarket.CheckToQuote(subject, XahauNetwork.Mainnet);
        }
        catch (Exception error) when (error is XahauTransactionException or XahauQuoteUnsupportedException or ArgumentException)
        {
            return Leave(Reasons.Fields, error.Message);
        }
        if (accounts.GetValueOrDefault(subject.Account) >= cap)
            return Leave(Reasons.Cap);

        IReadOnlyList<XahauTransactionResponse> transactions = header.Transactions!;
        // Every market holds the accounts of its transaction: where one of them was touched, nothing is loaded.
        Holdings ends = new();
        ends.Hold(LedgerIds.AccountRoot(subject.Account));
        if (subject is Payment payment)
            ends.Hold(LedgerIds.AccountRoot(payment.Destination));
        if (ends.TouchedBy(transactions, index) is { } early)
            return Leave(Reasons.Touched, early);

        string parent = header.ParentHash ?? throw new InvalidOperationException("The ledger names no parent.");
        string scope = Scope(ledger - 1);
        XahauMarketOptions options = new()
        {
            Ledger = XahauLedgerSpecifier.Hash(parent),
            BookDepth = bookDepth,
            MaxBookDepth = 400,
            MaxParallelRequests = 1,
        };
        try
        {
            await RulesAsync(StoreClient.Create(store, scope), options, token).ConfigureAwait(false);
        }
        catch (XahauQuoteUnsupportedException error)
        {
            return Leave(Reasons.Rules, error.Message);
        }

        Holdings market = new();
        int requests = 0;
        IXahauClient client = StoreClient.Create(store, scope, (request, answer) =>
        {
            requests++;
            market.Note(request, answer);
        });
        XahauQuote? quote = null;
        string? refused = null;
        try
        {
            quote = (await client.QuoteAsync(new[] { subject }, options, token).ConfigureAwait(false))[0];
        }
        catch (XahauQuoteUnsupportedException error)
        {
            refused = error.Message;
        }

        // Decided by what the market holds and by the transactions before, not by what the engine said.
        if (market.TouchedBy(transactions, index) is { } touched)
            return Leave(Reasons.Touched, touched);
        if (quote is null)
            return outcome with { Kind = Kinds.NotQuoted, Detail = refused, Requests = requests };

        write(Predicted + Prediction(quote).ToJsonString());

        IReadOnlyList<string> differences = QuoteComparison.Differences(quote, target);
        return outcome with
        {
            Kind = differences.Count == 0 ? Kinds.Equal : Kinds.Differs,
            Code = target.Meta.TransactionResult,
            // Read now, with the prediction written: a plan that was given by hashes has no classes of its own.
            Classes = Classes.Of(target),
            Differences = differences,
            Reservations = quote.Reservations
                .Select(reservation => $"{reservation.Kind} {string.Join(' ', reservation.Accounts)}".TrimEnd())
                .ToList(),
            Uncertain = quote.UncertainAccounts,
            Requests = requests,
            Depth = DepthOf(target.Meta),
        };
    }

    internal static string Scope(uint ledger) => "ledger-" + ledger.ToString(CultureInfo.InvariantCulture);

    private static async Task<uint> LedgerOfAsync(AnswerStore store, string hash, CancellationToken token)
    {
        JsonObject answer = await store.AskAsync(
            "tx", new JsonObject { ["command"] = "tx", ["transaction"] = hash, ["api_version"] = 2 }, token)
            .ConfigureAwait(false);
        return answer["ledger_index"]?.GetValue<uint>()
            ?? throw new InvalidOperationException($"The node does not say in which ledger {hash} is.");
    }

    private static async Task<(XahauLedgerHeader, XahauTransactionResponse)> ReadAsync(
        AnswerStore store, uint ledger, string hash, CancellationToken token)
    {
        LedgerResponse page = (await StoreClient.Create(store, Scope(ledger)).Request<LedgerResponse>(
            new LedgerRequest { Ledger = XahauLedgerSpecifier.Index(ledger), Transactions = true, Expand = true }, token)
            .ConfigureAwait(false)).Result;
        if (page.Validated != true || page.Ledger?.Transactions is not { } transactions)
            throw new InvalidOperationException($"Ledger {ledger} is not validated, or has no transactions.");
        XahauTransactionResponse target = transactions
            .FirstOrDefault(one => string.Equals(one.Hash, hash, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Ledger {ledger} does not have {hash}.");
        return (page.Ledger, target);
    }

    /// <summary>The rules of the ledger of the options, as the library reads them.</summary>
    /// <exception cref="XahauQuoteUnsupportedException">They are refused.</exception>
    internal static async Task<(LedgerReader Reader, EngineRules Rules)> RulesAsync(
        IXahauClient client, XahauMarketOptions options, CancellationToken token)
    {
        LedgerReader reader = await LedgerReader.OpenAsync(client, options, token).ConfigureAwait(false);
        AmendmentsEntry? amendments = await reader
            .EntryAsync<AmendmentsEntry>(XahauLedgerEntrySelector.Index(LedgerIds.Amendments()), token)
            .ConfigureAwait(false);
        return (reader, EngineRules.From(amendments?.Amendments?.ToList() ?? new List<string>(), []));
    }

    private static int DepthOf(XahauTransactionMetadata meta)
        => (meta.AffectedNodes ?? [])
            .Where(node => node.LedgerEntryTypeName == "Offer" && node.Kind != AffectedNodeKind.Created
                && node.FinalFields?.Json is not null)
            .Select(node => (JsonElement)node.FinalFields!.Json!)
            .GroupBy(offer => (Classes.Asset(offer.GetProperty("TakerPays")), Classes.Asset(offer.GetProperty("TakerGets"))))
            .Select(book => book.Count())
            .DefaultIfEmpty(0)
            .Max();

    private static JsonObject Prediction(XahauQuote quote)
    {
        static JsonNode? Amount(XahauAmount? amount) => amount is null ? null : JsonValue.Create(amount.ToString());
        static JsonArray List(IEnumerable<JsonNode> items) => new(items.ToArray());
        XahauPlacedOffer? placed = (quote as XahauOfferQuote)?.Placed;
        return new JsonObject
        {
            ["result"] = quote.EngineResult,
            ["spent"] = Amount(quote.Spent),
            ["received"] = Amount(quote.Received),
            ["offers"] = List(quote.Offers.Select(offer => (JsonNode)new JsonObject
            {
                ["id"] = offer.OfferId,
                ["change"] = offer.Change.ToString(),
                ["takerPays"] = Amount(offer.TakerPays),
                ["takerGets"] = Amount(offer.TakerGets),
                ["paid"] = Amount(offer.Paid),
                ["received"] = Amount(offer.Received),
            })),
            ["accounts"] = List(quote.Accounts.Select(account => (JsonNode)new JsonObject
            {
                ["account"] = account.Account,
                ["balance"] = Amount(account.Balance),
                ["ownerCount"] = account.OwnerCount,
                ["sequence"] = account.Sequence,
            })),
            ["lines"] = List(quote.Lines.Select(line => (JsonNode)new JsonObject
            {
                ["account"] = line.Account,
                ["peer"] = line.Peer,
                ["currency"] = line.Currency,
                ["balance"] = Amount(line.Balance),
            })),
            ["placed"] = placed is null
                ? null
                : new JsonObject
                {
                    ["id"] = placed.OfferId,
                    ["takerPays"] = Amount(placed.TakerPays),
                    ["takerGets"] = Amount(placed.TakerGets),
                    ["quality"] = placed.Quality.Value.ToString("X16", CultureInfo.InvariantCulture),
                },
        };
    }

    private static string Summarize(IReadOnlyList<Outcome> outcomes, ReplayPlan plan)
    {
        StringBuilder text = new(Summary + "\n\n");
        void Line(string line) => text.Append(line).Append('\n');
        void Counts(string title, IEnumerable<string> values)
        {
            Line($"\n### {title}\n");
            foreach (IGrouping<string, string> group in values.GroupBy(value => value)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal))
            {
                Line($"- {group.Key}: {group.Count()}");
            }
        }

        List<Outcome> quoted = outcomes.Where(one => one.Kind is Kinds.Equal or Kinds.Differs).ToList();
        List<Outcome> reserved = quoted.Where(one => one.Reservations.Count > 0).ToList();
        Line($"Cases in the plan: {plan.Cases.Count}; run: {outcomes.Count}; quoted and compared: {quoted.Count}.");
        Line($"With a reservation: {reserved.Count}"
            + (quoted.Count > 0 ? $" ({(100.0 * reserved.Count / quoted.Count).ToString("F1", CultureInfo.InvariantCulture)} %)." : "."));
        if (quoted.Count > 0)
        {
            int[] requests = quoted.Select(one => one.Requests).Order().ToArray();
            IGrouping<string, Outcome> busiest = quoted.GroupBy(one => one.Account!).MaxBy(group => group.Count())!;
            Line($"Requests for a quote: median {requests[requests.Length / 2]}, highest {requests[^1]}.");
            Line($"Offers of one book taken or removed: highest {quoted.Max(one => one.Depth)}; "
                + $"more than 20 in {quoted.Count(one => one.Depth > 20)} cases, more than 50 in {quoted.Count(one => one.Depth > 50)}.");
            Line($"The account with the most cases has {busiest.Count()} of {quoted.Count}.");
        }

        Counts("Outcomes", outcomes.Select(one => one.Kind));
        Counts("Left out, by reason", outcomes.Where(one => one.Kind == Kinds.LeftOut).Select(one => one.Reason!));
        Counts("Compared, by code", quoted.Select(one => one.Code!));
        Counts("Compared, by class", quoted.SelectMany(one => one.Classes));
        Counts("Reservations", reserved.SelectMany(one => one.Reservations.Select(value => value.Split(' ')[0])));
        Counts("Uncertain accounts", quoted.SelectMany(one => one.Uncertain));

        void Listed(string title, IEnumerable<Outcome> cases)
        {
            Line($"\n### {title}\n");
            foreach (Outcome one in cases)
            {
                Line($"- `{one.Hash}` ledger {one.Ledger} {one.Code} {one.Detail}".TrimEnd());
                foreach (string difference in one.Differences)
                    Line($"  - {difference}");
            }
        }

        Listed("Differences of quotes without a reservation",
            quoted.Where(one => one.Kind == Kinds.Differs && one.Reservations.Count == 0));
        Listed("Differences of quotes with a reservation", reserved.Where(one => one.Kind == Kinds.Differs));
        Listed("Not quoted", outcomes.Where(one => one.Kind == Kinds.NotQuoted));
        Listed("Failed", outcomes.Where(one => one.Kind == Kinds.Failed));
        return text.ToString();
    }
}
