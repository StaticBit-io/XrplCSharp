using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Ledger;
using Xahau.Utils;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>ledger_entry</c>: one ledger object, by id or by what its id is made of. The answer is a
/// <see cref="LedgerEntryResponse"/>. An object that is not there is the error <c>entryNotFound</c>.
/// </summary>
public sealed class LedgerEntryRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public LedgerEntryRequest()
        : base("ledger_entry")
    {
    }

    /// <summary>Which object.</summary>
    [JsonIgnore]
    public XahauLedgerEntrySelector? Selector { get; set; }

    /// <summary>Whether the node sends the bytes. They are read into the same classes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
    {
        if (Selector is null)
            throw new ArgumentException("A ledger_entry request needs a Selector.", "request");
        JsonNode value = Selector.Value();
        json[Selector.Name] = value;
        XahauAccounts.Classic(json, network, "account_root", "app_loader");
        XahauAccounts.Classic(value, network, "account", "accounts", "owner", "authorized");
    }
}

/// <summary>
/// Which ledger object <c>ledger_entry</c> gives: a member of the request and its value. The factories cover the kinds
/// the node takes; <see cref="Raw"/> is for any other.
/// </summary>
public sealed class XahauLedgerEntrySelector
{
    private readonly string _json;

    private XahauLedgerEntrySelector(string name, JsonNode value)
    {
        Name = name;
        _json = value.ToJsonString();
    }

    /// <summary>The name of the member of the request.</summary>
    public string Name { get; }

    /// <summary>A copy of the value of that member.</summary>
    public JsonNode Value() => JsonNode.Parse(_json)!;

    /// <summary>The object with this id, of any type.</summary>
    public static XahauLedgerEntrySelector Index(string id) => Text("index", id);

    /// <summary>The root of an account.</summary>
    public static XahauLedgerEntrySelector AccountRoot(string account) => Text("account_root", account);

    /// <summary>The trust line between two accounts.</summary>
    public static XahauLedgerEntrySelector RippleState(string account1, string account2, string currency)
    {
        ArgumentException.ThrowIfNullOrEmpty(account1);
        ArgumentException.ThrowIfNullOrEmpty(account2);
        ArgumentException.ThrowIfNullOrEmpty(currency);
        return new("ripple_state", new JsonObject
        {
            ["accounts"] = new JsonArray(account1, account2),
            ["currency"] = currency,
        });
    }

    /// <summary>An offer by its owner and the sequence number that placed it.</summary>
    public static XahauLedgerEntrySelector Offer(string account, uint sequence) => Pair("offer", "account", account, "seq", sequence);

    /// <summary>The check with this id.</summary>
    public static XahauLedgerEntrySelector Check(string id) => Text("check", id);

    /// <summary>An escrow by its owner and sequence number.</summary>
    public static XahauLedgerEntrySelector Escrow(string owner, uint sequence) => Pair("escrow", "owner", owner, "seq", sequence);

    /// <summary>The payment channel with this id.</summary>
    public static XahauLedgerEntrySelector PayChannel(string id) => Text("payment_channel", id);

    /// <summary>The permission of one account for another to pay it.</summary>
    public static XahauLedgerEntrySelector DepositPreauth(string owner, string authorized)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        ArgumentException.ThrowIfNullOrEmpty(authorized);
        return new("deposit_preauth", new JsonObject { ["owner"] = owner, ["authorized"] = authorized });
    }

    /// <summary>A ticket by its account and number.</summary>
    public static XahauLedgerEntrySelector Ticket(string account, uint ticketSequence)
        => Pair("ticket", "account", account, "ticket_seq", ticketSequence);

    /// <summary>A page of the list of objects an account owns.</summary>
    public static XahauLedgerEntrySelector OwnerDirectory(string owner, uint page = 0)
        => Pair("directory", "owner", owner, "sub_index", page);

    /// <summary>A page of the directory with this root.</summary>
    public static XahauLedgerEntrySelector Directory(string root, uint page = 0)
        => Pair("directory", "dir_root", root, "sub_index", page);

    /// <summary>A price oracle by its owner and number.</summary>
    public static XahauLedgerEntrySelector Oracle(string account, uint oracleDocumentId)
        => Pair("oracle", "account", account, "oracle_document_id", oracleDocumentId);

    /// <summary>The object that lists the hooks of an account.</summary>
    public static XahauLedgerEntrySelector Hook(string account)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        return new("hook", new JsonObject { ["account"] = account });
    }

    /// <summary>The code of a hook by its hash.</summary>
    public static XahauLedgerEntrySelector HookDefinition(string hookHash) => Text("hook_definition", hookHash);

    /// <summary>An entry of the state of hooks on an account; key and namespace are 64 hex digits.</summary>
    public static XahauLedgerEntrySelector HookState(string account, string key, string namespaceId)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(namespaceId);
        return new("hook_state", new JsonObject { ["account"] = account, ["key"] = key, ["namespace_id"] = namespaceId });
    }

    /// <summary>A transaction that a hook emitted and that no ledger has taken yet, by its id.</summary>
    public static XahauLedgerEntrySelector EmittedTransaction(string transactionId) => Text("emitted_txn", transactionId);

    /// <summary>A URI token by its issuer and URI.</summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="uri">The URI itself, not its hex form: the node takes its characters for the bytes.</param>
    public static XahauLedgerEntrySelector UriToken(string issuer, string uri)
    {
        ArgumentException.ThrowIfNullOrEmpty(issuer);
        ArgumentException.ThrowIfNullOrEmpty(uri);
        return new("uri_token", new JsonObject { ["account"] = issuer, ["uri"] = uri });
    }

    /// <summary>The URI token with this id.</summary>
    public static XahauLedgerEntrySelector UriTokenById(string id) => Text("uri_token", id);

    /// <summary>The scheduled execution of an account at a time.</summary>
    /// <param name="owner">The account.</param>
    /// <param name="startTime">The time, in seconds since 2000-01-01T00:00:00Z.</param>
    public static XahauLedgerEntrySelector Cron(string owner, uint startTime) => Pair("cron", "owner", owner, "time", startTime);

    /// <summary>The record of the newest validator list of a publisher key, in hex.</summary>
    public static XahauLedgerEntrySelector ImportVlSequence(string publicKey) => Key("import_vlseq", publicKey);

    /// <summary>The manifest object of a validator or publisher key, in hex.</summary>
    public static XahauLedgerEntrySelector Manifest(string publicKey) => Key("manifest_entry", publicKey);

    /// <summary>The app loader object of an account.</summary>
    public static XahauLedgerEntrySelector AppLoader(string account) => Text("app_loader", account);

    /// <summary>The random numbers of the ledger.</summary>
    public static XahauLedgerEntrySelector Random() => new("random", JsonValue.Create(true));

    /// <summary>The list of amendments.</summary>
    public static XahauLedgerEntrySelector Amendments() => Text("amendments", LedgerIds.Amendments());

    /// <summary>The fees and reserves.</summary>
    public static XahauLedgerEntrySelector FeeSettings() => Text("fee", LedgerIds.FeeSettings());

    /// <summary>The report of the active validators.</summary>
    public static XahauLedgerEntrySelector UnlReport() => Text("unl_report", LedgerIds.UnlReport());

    /// <summary>The validators taken out for a while.</summary>
    public static XahauLedgerEntrySelector NegativeUnl() => Text("nunl", LedgerIds.NegativeUnl());

    /// <summary>A kind that has no factory here, with the member and value the node reads.</summary>
    public static XahauLedgerEntrySelector Raw(string name, JsonNode value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(name, value);
    }

    private static XahauLedgerEntrySelector Text(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return new(name, JsonValue.Create(value)!);
    }

    private static XahauLedgerEntrySelector Pair(string name, string member, string value, string number, uint sequence)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return new(name, new JsonObject { [member] = value, [number] = sequence });
    }

    private static XahauLedgerEntrySelector Key(string name, string publicKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(publicKey);
        return new(name, new JsonObject { ["public_key"] = publicKey });
    }
}

/// <summary>The answer to <c>ledger_entry</c>.</summary>
public sealed class LedgerEntryResponse : XahauLedgerResponse
{
    /// <summary>The id of the object.</summary>
    [JsonPropertyName("index")]
    public string? Index { get; init; }

    /// <summary>The object, unless binary. <see cref="Entry"/> has it from either form.</summary>
    [JsonPropertyName("node")]
    public XahauLedgerEntry? Node { get; init; }

    /// <summary>The bytes of the object in hex, when binary.</summary>
    [JsonPropertyName("node_binary")]
    public string? NodeBinary { get; init; }

    /// <summary>The object; one that cannot be read is a <see cref="XahauLedgerEntryUnknown"/>.</summary>
    [JsonIgnore]
    public XahauLedgerEntry? Entry => Node ?? (NodeBinary is null ? null : XahauBinary.ReadLedgerEntry(NodeBinary, Index));
}
