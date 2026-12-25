using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Ledger;

using Xrpl.Client.Exceptions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>account_namespace</c>: the state that hooks keep in one namespace of an account. The answer is an
/// <see cref="AccountNamespaceResponse"/>.
/// </summary>
/// <remarks>
/// A namespace exists only while it has entries: for one without, the node answers with the error
/// <c>namespaceNotFound</c>. <see cref="XahauPagedRequest{TResponse}.Limit"/> is between 10 and 400, 200 by default.
/// </remarks>
public sealed class AccountNamespaceRequest : XahauPagedRequest<AccountNamespaceResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountNamespaceRequest()
        : base("account_namespace")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>The namespace, 64 hex digits.</summary>
    [JsonPropertyName("namespace_id")]
    public string? NamespaceId { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");

    internal override void Check(AccountNamespaceResponse page)
    {
        if (page.MarkerNotFound && page.Marker is not null)
        {
            throw new XrplException(
                "The node does not find the marker of 'account_namespace' in the namespace, so what was read is not the "
                + "whole of it. Start again.");
        }
    }
}

/// <summary>A page of <c>account_namespace</c>.</summary>
public sealed class AccountNamespaceResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The namespace, as the request gave it.</summary>
    [JsonPropertyName("namespace_id")]
    public string? NamespaceId { get; init; }

    /// <summary>
    /// The entries, each a <see cref="HookStateEntry"/>. One that cannot be read is a
    /// <see cref="XahauLedgerEntryUnknown"/>.
    /// </summary>
    [JsonPropertyName("namespace_entries")]
    public IReadOnlyList<XahauLedgerEntry>? Entries { get; init; }

    // What the node puts in place of the entries when the marker points at nothing (AccountNamespace.cpp).
    [JsonInclude]
    [JsonPropertyName("account_objects")]
    internal IReadOnlyList<JsonElement>? NotFound { get; init; }

    /// <summary>
    /// Whether the node did not find the <c>Marker</c> of the request, such as one of another ledger whose entry is gone.
    /// The page then has no entries and no successor, which says nothing about the namespace.
    /// </summary>
    [JsonIgnore]
    public bool MarkerNotFound => NotFound is not null;

    /// <summary>The limit that applied; only on a page that has a successor.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}
