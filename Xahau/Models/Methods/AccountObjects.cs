using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Ledger;

namespace Xahau.Models.Methods;

/// <summary><c>account_objects</c>: the ledger objects an account owns. The answer is an <see cref="AccountObjectsResponse"/>.</summary>
public sealed class AccountObjectsRequest : XahauPagedRequest<AccountObjectsResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountObjectsRequest()
        : base("account_objects")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>
    /// Only objects of this type: the name in <see cref="XahauLedgerEntryType"/>, such as
    /// <c>nameof(XahauLedgerEntryType.Hook)</c>, or the name <c>ledger_entry</c> has for it, such as <c>hook</c>.
    /// </summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    /// <summary>Whether to give only the objects that keep the account from being deleted.</summary>
    [JsonPropertyName("deletion_blockers_only")]
    public bool? DeletionBlockersOnly { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>A page of <c>account_objects</c>.</summary>
public sealed class AccountObjectsResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The objects. One that cannot be read is a <see cref="XahauLedgerEntryUnknown"/>.</summary>
    [JsonPropertyName("account_objects")]
    public IReadOnlyList<XahauLedgerEntry>? AccountObjects { get; init; }

    /// <summary>The limit that applied; only on a page that has a successor.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}
