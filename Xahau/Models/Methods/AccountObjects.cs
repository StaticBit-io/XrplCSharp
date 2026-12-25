using System;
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
    /// <c>nameof(XahauLedgerEntryType.Hook)</c>, or the name <c>ledger_entry</c> has for it, such as <c>hook</c>, in any
    /// case. The client sends the latter.
    /// </summary>
    [JsonIgnore]
    public string? Type { get; set; }

    [JsonInclude]
    [JsonPropertyName("type")]
    internal string? TypeMember => XahauTypeFilter.Sent(Type);

    /// <summary>
    /// Whether to give only the objects of the kinds that the node lists as keeping an account from being deleted
    /// (<c>AccountObjects.cpp</c>). Walk all pages: the node filters what it has looked at.
    /// </summary>
    /// <remarks>
    /// <b>An empty answer does not mean that the account can be deleted.</b> <c>AccountDelete</c> is also refused, among
    /// other things, for hook state or installed hooks, for an account that has issued URI tokens, was created by an import
    /// or has a manifest, and for owned objects that the list of this method leaves out, such as a <c>Cron</c>
    /// (<c>DeleteAccount.cpp</c>). A type this library does not know is refused here: the node would answer with an empty list.
    /// </remarks>
    [JsonPropertyName("deletion_blockers_only")]
    public bool? DeletionBlockersOnly { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
    {
        if (DeletionBlockersOnly == true && Type is not null && !XahauTypeFilter.IsKnown(Type))
        {
            throw new ArgumentException(
                $"'{Type}' is not a ledger entry type this library knows, and the node would answer with an empty list, which "
                + "reads as nothing blocking the deletion.",
                "request");
        }
        XahauAccounts.Classic(json, network, "account");
    }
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
