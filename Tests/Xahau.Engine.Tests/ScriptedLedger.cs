using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Quotes;
using Xahau.Utils;

using Xrpl.Amounts;

using Codec = Xrpl.AddressCodec.XrplCodec;

namespace Xahau.Engine.Tests;

/// <summary>One request the scripted ledger got.</summary>
/// <param name="Command">The command.</param>
/// <param name="What">The id of the object, the book or the marker.</param>
internal sealed record Sent(string Command, string What)
{
    public override string ToString() => $"{Command} {What}";
}

/// <summary>
/// A node that answers from a dictionary of entries, as far as the loader asks one, and records what it was asked. Its
/// answers have the form of those of xahaud 2026.12.7, the one that an object is not there included.
/// </summary>
internal sealed class ScriptedLedger
{
    internal const uint Index = 100;
    internal const uint CloseTime = 800_000_000;
    internal static readonly string Hash = new('A', 64);

    private readonly Dictionary<string, JsonObject> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<JsonObject>> _books = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _directories = new(StringComparer.Ordinal);
    private readonly List<Sent> _sent = new();
    private int _open;
    private bool _built;

    internal ScriptedLedger()
    {
        Enabled = AmendmentClasses.All
            .Where(entry => entry.Class == AmendmentClass.AssumedOn && !entry.Retired)
            .Select(entry => entry.Id)
            .Append(AmendmentClasses.Named("PaychanAndEscrowForTokens").Id)
            .Append(AmendmentClasses.Named("fixUniversalNumber").Id)
            .ToList();
    }

    /// <summary>The ways that <c>ripple_path_find</c> answers with: the <c>paths_computed</c> of each.</summary>
    internal List<JsonArray> Alternatives { get; } = new();

    /// <summary>The <c>ripple_path_find</c> requests as they were made.</summary>
    internal List<RipplePathFindRequest> PathRequests { get; } = new();

    /// <summary>The amendments of the ledger.</summary>
    internal List<string> Enabled { get; }

    /// <summary>The offers of a page of a directory.</summary>
    internal int PageSize { get; set; } = 32;

    /// <summary>How long an answer takes; none by default, so that requests are answered in the order they are made.</summary>
    internal TimeSpan Delay { get; set; }

    /// <summary>Whether an answer comes after the caller has gone on, so that requests can be open together.</summary>
    internal bool Yields { get; set; }

    /// <summary>Changes an answer before it is given: the request, and the answer as the node would write it.</summary>
    internal Func<Sent, JsonObject, JsonObject> Tamper { get; set; }

    /// <summary>Called with each request before it is answered.</summary>
    internal Action<Sent> OnRequest { get; set; }

    /// <summary>Called with each request and the token it was made with, before it is answered.</summary>
    internal Action<Sent, CancellationToken> OnAnswering { get; set; }

    internal IReadOnlyList<Sent> Requests
    {
        get
        {
            lock (_sent)
                return _sent.ToList();
        }
    }

    /// <summary>The most requests that were open at once.</summary>
    internal int MostOpen { get; private set; }

    internal IXahauClient Client()
    {
        IXahauClient client = DispatchProxy.Create<IXahauClient, Proxy>();
        ((Proxy)(object)client).Ledger = this;
        return client;
    }

    internal static string Id(string account) => Convert.ToHexString(Codec.DecodeAccountID(account));

    internal static JsonNode Json(XahauAmount amount) => amount.IsNative
        ? JsonValue.Create(amount.Value)
        : new JsonObject { ["currency"] = amount.Currency, ["issuer"] = amount.Issuer, ["value"] = amount.Value };

    internal void Put(string index, string type, JsonObject fields)
    {
        fields["LedgerEntryType"] = type;
        fields["index"] = index;
        _entries[index] = fields;
    }

    internal JsonObject Entry(string index) => _entries[index];

    internal void Remove(string index) => _entries.Remove(index);

    internal void Account(
        string address,
        long drops = 100_000_000,
        uint flags = 0,
        uint owners = 1,
        uint sequence = 5,
        uint transferRate = 0)
    {
        JsonObject fields = new()
        {
            ["Account"] = address,
            ["Balance"] = drops.ToString(CultureInfo.InvariantCulture),
            ["Flags"] = flags,
            ["OwnerCount"] = owners,
            ["Sequence"] = sequence,
        };
        if (transferRate != 0)
            fields["TransferRate"] = transferRate;
        Put(LedgerIds.AccountRoot(address), "AccountRoot", fields);
    }

    /// <summary>A trust line; the balance is what <paramref name="holder"/> has of the token of <paramref name="issuer"/>.</summary>
    /// <returns>Its id.</returns>
    internal string Line(
        string holder,
        string issuer,
        string balance = "0",
        string currency = "USD",
        string holderLimit = "1000",
        string issuerLimit = "0",
        uint flags = 0,
        string lockedForHolder = null)
    {
        bool holderIsLow = string.CompareOrdinal(Id(holder), Id(issuer)) < 0;
        JsonObject Amount(string value, string of) => new() { ["currency"] = currency, ["issuer"] = of, ["value"] = value };
        static string Negated(string value) => value == "0" ? value : value.StartsWith('-') ? value[1..] : "-" + value;

        JsonObject fields = new()
        {
            ["Balance"] = Amount(holderIsLow ? balance : Negated(balance), "rrrrrrrrrrrrrrrrrrrrBZbvji"),
            ["LowLimit"] = Amount(holderIsLow ? holderLimit : issuerLimit, holderIsLow ? holder : issuer),
            ["HighLimit"] = Amount(holderIsLow ? issuerLimit : holderLimit, holderIsLow ? issuer : holder),
            // The holder counts the line towards its reserve.
            ["Flags"] = flags | (holderIsLow ? 0x00010000u : 0x00020000u),
        };
        if (lockedForHolder is not null)
        {
            fields["LockedBalance"] = Amount(holderIsLow ? lockedForHolder : Negated(lockedForHolder), "rrrrrrrrrrrrrrrrrrrrBZbvji");
            fields["LockCount"] = 1;
        }

        string index = LedgerIds.RippleState(holder, issuer, currency);
        Put(index, "RippleState", fields);
        return index;
    }

    /// <summary>An offer, at the end of the directory of its price.</summary>
    /// <returns>Its id.</returns>
    internal string Offer(
        string owner, uint sequence, XahauAmount pays, XahauAmount gets, uint? expiration = null, bool inBook = true,
        ulong? price = null)
    {
        EngineCurrency currency = new();
        ulong quality = price ?? XrplQuality.FromAmounts(currency.In(pays), currency.In(gets), TestULayeredDebits.XahauRules()).Value;
        string directory = LedgerIds.BookBase(pays.Currency, pays.Issuer, gets.Currency, gets.Issuer)
            + quality.ToString("X16", CultureInfo.InvariantCulture);
        string index = LedgerIds.Offer(owner, sequence);
        JsonObject fields = new()
        {
            ["Account"] = owner,
            ["Sequence"] = sequence,
            ["TakerPays"] = Json(pays),
            ["TakerGets"] = Json(gets),
            ["BookDirectory"] = directory,
            ["BookNode"] = "0",
        };
        if (expiration is { } at)
            fields["Expiration"] = at;
        Put(index, "Offer", fields);
        if (inBook)
        {
            string key = Key(Issue(pays), Issue(gets));
            if (!_books.TryGetValue(key, out List<JsonObject> list))
                _books[key] = list = new List<JsonObject>();
            list.Add(fields);
        }
        return index;
    }

    /// <summary>Takes an offer out of the ledger and out of its book.</summary>
    internal void Cancel(string index)
    {
        Remove(index);
        foreach (List<JsonObject> book in _books.Values)
            book.RemoveAll(offer => string.Equals(offer["index"].GetValue<string>(), index, StringComparison.OrdinalIgnoreCase));
    }

    internal void Ticket(string account, uint number)
        => Put(LedgerIds.Ticket(account, number), "Ticket", new JsonObject { ["Account"] = account, ["TicketSequence"] = number });

    internal void Preauth(string owner, string authorized)
        => Put(
            LedgerIds.DepositPreauth(owner, authorized),
            "DepositPreauth",
            new JsonObject { ["Account"] = owner, ["Authorize"] = authorized });

    internal void Hook(string account, params string[] hashes)
    {
        JsonArray hooks = new(hashes.Select(hash => (JsonNode)new JsonObject
        {
            ["Hook"] = hash is null ? new JsonObject() : new JsonObject { ["HookHash"] = hash },
        }).ToArray());
        Put(LedgerIds.Hook(account), "Hook", new JsonObject { ["Account"] = account, ["Hooks"] = hooks });
        foreach (string hash in hashes.Where(hash => hash is not null))
            Put(LedgerIds.HookDefinition(hash), "HookDefinition", new JsonObject { ["HookHash"] = hash });
    }

    internal static XahauIssue Issue(XahauAmount amount)
        => amount.IsNative ? XahauIssue.Native : XahauIssue.Read(amount.Currency, amount.Issuer);

    internal static string Key(XahauIssue pays, XahauIssue gets)
    {
        static string Asset(XahauIssue issue)
            => issue.IsNative ? "XAH" : $"{new EngineCurrency().In(issue).Currency}/{issue.Issuer}";
        return $"{Asset(pays)}>{Asset(gets)}";
    }

    /// <summary>The offers of a book as the ledger orders them: by price, and by their place in the directory.</summary>
    internal IReadOnlyList<JsonObject> Book(XahauIssue pays, XahauIssue gets)
        => _books.TryGetValue(Key(pays, gets), out List<JsonObject> list)
            ? list.OrderBy(offer => offer["BookDirectory"].GetValue<string>(), StringComparer.Ordinal).ToList()
            : new List<JsonObject>();

    // The pages of the directories of the books, in the size set now.
    private void Build()
    {
        if (_built)
            return;
        _built = true;

        Put(LedgerIds.Amendments(), "Amendments", new JsonObject
        {
            ["Amendments"] = new JsonArray(Enabled.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
        });
        if (!_entries.ContainsKey(LedgerIds.FeeSettings()))
        {
            Put(LedgerIds.FeeSettings(), "FeeSettings", new JsonObject
            {
                ["BaseFeeDrops"] = "10",
                ["ReserveBaseDrops"] = "1000000",
                ["ReserveIncrementDrops"] = "200000",
            });
        }

        foreach (IGrouping<string, JsonObject> directory in _books.Values.SelectMany(list => list)
            .GroupBy(offer => offer["BookDirectory"].GetValue<string>()).ToList())
        {
            JsonObject[] offers = directory.ToArray();
            int pages = (offers.Length + PageSize - 1) / PageSize;
            for (int page = 0; page < pages; page++)
            {
                string id = LedgerIds.DirectoryPage(directory.Key, (ulong)page);
                JsonObject[] listed = offers.Skip(page * PageSize).Take(PageSize).ToArray();
                JsonObject fields = new()
                {
                    ["RootIndex"] = directory.Key,
                    ["Indexes"] = new JsonArray(listed.Select(offer => (JsonNode)offer["index"].GetValue<string>()).ToArray()),
                };
                if (page + 1 < pages)
                    fields["IndexNext"] = (page + 1).ToString("X", CultureInfo.InvariantCulture);
                foreach (JsonObject offer in listed)
                    offer["BookNode"] = page.ToString("X", CultureInfo.InvariantCulture);
                Put(id, "DirectoryNode", fields);
                if (page == 0)
                    _directories[directory.Key] = id;
            }
        }
    }

    private static JsonObject Answered(JsonObject answer)
    {
        answer["ledger_hash"] = Hash;
        answer["ledger_index"] = Index;
        answer["validated"] = true;
        return answer;
    }

    private (Sent Sent, JsonObject Answer) Answer(XahauRequest request)
    {
        Build();
        switch (request)
        {
            case LedgerRequest ledger:
                return (new Sent("ledger", ledger.Ledger.ToString()), Answered(new JsonObject
                {
                    ["ledger"] = new JsonObject
                    {
                        ["ledger_index"] = Index,
                        ["ledger_hash"] = Hash,
                        ["close_time"] = CloseTime,
                        ["closed"] = true,
                    },
                }));

            case LedgerEntryRequest entry:
                string id = entry.Selector.Value().GetValue<string>();
                Assert(entry.Ledger);
                Sent sent = new("ledger_entry", id);
                if (_entries.TryGetValue(id, out JsonObject node))
                    return (sent, Answered(new JsonObject { ["index"] = id, ["node"] = node.DeepClone() }));
                return (sent, new JsonObject
                {
                    ["error"] = "entryNotFound",
                    ["error_code"] = 98,
                    ["request"] = new JsonObject { ["command"] = "ledger_entry", ["index"] = id, ["ledger_hash"] = Hash },
                    ["status"] = "error",
                });

            case BookOffersRequest book:
                Assert(book.Ledger);
                return (new Sent("book_offers", Key(book.TakerPays, book.TakerGets)), Answered(new JsonObject
                {
                    ["offers"] = new JsonArray(Book(book.TakerPays, book.TakerGets)
                        .Take((int)Math.Min(book.Limit ?? 60, 100))
                        .Select(offer => offer.DeepClone()).ToArray()),
                }));

            case LedgerDataRequest data:
                Assert(data.Ledger);
                string marker = data.Marker!.Value.GetString();
                List<KeyValuePair<string, string>> after = _directories
                    .Where(pair => string.CompareOrdinal(pair.Key, marker) > 0).ToList();
                JsonArray state = new(after.Take((int)data.Limit!.Value)
                    .Select(pair => _entries[pair.Value].DeepClone()).ToArray());
                JsonObject page = new() { ["state"] = state };
                if (after.Count > state.Count)
                    page["marker"] = after[state.Count - 1].Key;
                return (new Sent("ledger_data", marker), Answered(page));

            case RipplePathFindRequest find:
                Assert(find.Ledger);
                PathRequests.Add(find);
                return (new Sent("ripple_path_find", find.DestinationAccount), Answered(new JsonObject
                {
                    ["source_account"] = find.SourceAccount,
                    ["destination_account"] = find.DestinationAccount,
                    ["destination_amount"] = Json(find.DestinationAmount),
                    ["alternatives"] = new JsonArray(Alternatives.Select(paths => (JsonNode)new JsonObject
                    {
                        ["source_amount"] = "1",
                        ["paths_computed"] = paths.DeepClone(),
                        ["paths_canonical"] = new JsonArray(),
                    }).ToArray()),
                }));

            default:
                throw new NotSupportedException($"The scripted ledger has no answer to {request.GetType().Name}.");
        }

        static void Assert(XahauLedgerSpecifier ledger)
        {
            if (ledger?.LedgerHash != Hash)
                throw new InvalidOperationException($"A request for another ledger than the one by its hash: {ledger}.");
        }
    }

    private async Task<XahauResponse<T>> RespondAsync<T>(XahauRequest request, CancellationToken token)
    {
        (Sent sent, JsonObject answer) = Answer(request);
        lock (_sent)
        {
            _sent.Add(sent);
            MostOpen = Math.Max(MostOpen, ++_open);
        }

        try
        {
            OnRequest?.Invoke(sent);
            OnAnswering?.Invoke(sent, token);
            if (Yields)
                await Task.Yield();
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, token);
            token.ThrowIfCancellationRequested();
            answer = Tamper?.Invoke(sent, answer) ?? answer;
            byte[] bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
            if (answer.ContainsKey("error"))
                throw new XahauNodeException(XahauRawJson.Own(bytes));
            return new XahauResponse<T>(JsonSerializer.Deserialize<T>(bytes, XahauJsonOptions.Default));
        }
        finally
        {
            lock (_sent)
                _open--;
        }
    }

    /// <summary>The client over this ledger: it answers requests and knows its network, and nothing else is asked.</summary>
    public class Proxy : DispatchProxy
    {
        private static readonly MethodInfo Respond = typeof(ScriptedLedger)
            .GetMethod(nameof(RespondAsync), BindingFlags.NonPublic | BindingFlags.Instance);

        internal ScriptedLedger Ledger { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == "get_Network")
                return XahauNetwork.Testnet;
            if (targetMethod.Name == nameof(IXahauClient.Request) && args[0] is XahauRequest request)
            {
                return Respond.MakeGenericMethod(targetMethod.GetGenericArguments())
                    .Invoke(Ledger, new[] { request, args[1] });
            }
            throw new NotSupportedException($"The loader has no business with {targetMethod.Name}.");
        }
    }
}
