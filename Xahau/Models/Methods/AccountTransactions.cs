using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>account_tx</c>: the validated transactions that concern an account. The answer is an
/// <see cref="AccountTransactionsResponse"/>.
/// </summary>
/// <remarks>
/// The range is <see cref="LedgerIndexMin"/> to <see cref="LedgerIndexMax"/>, or one ledger in
/// <see cref="XahauLedgerRequest.Ledger"/>, not both; without either it is all the history the node has. A node of version
/// 2 of the API refuses a bound outside that history.
/// </remarks>
public sealed class AccountTransactionsRequest : XahauPagedRequest<AccountTransactionsResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountTransactionsRequest()
        : base("account_tx")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>The first ledger of the range; <c>null</c> or -1 for the oldest the node has.</summary>
    [JsonPropertyName("ledger_index_min")]
    public long? LedgerIndexMin { get; set; }

    /// <summary>The last ledger of the range; <c>null</c> or -1 for the newest validated one.</summary>
    [JsonPropertyName("ledger_index_max")]
    public long? LedgerIndexMax { get; set; }

    /// <summary>Whether the node sends the bytes. They are read into the same classes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }

    /// <summary>Whether to go from the oldest to the newest; the default is the other way.</summary>
    [JsonPropertyName("forward")]
    public bool? Forward { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");

    // No ledger is put in: without one the node reads its whole history, which the range of the first page then fixes.
    internal override void BeginPages()
    {
    }

    internal override void Pin(AccountTransactionsResponse first)
    {
        if (first.LedgerIndexMin is not uint min || first.LedgerIndexMax is not uint max)
            throw new XrplException("The answer to 'account_tx' names no range, so its next page cannot be asked for.");
        Ledger = null;
        LedgerIndexMin = min;
        LedgerIndexMax = max;
    }
}

/// <summary>A page of <c>account_tx</c>.</summary>
public sealed class AccountTransactionsResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as the request gave it.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The first ledger of the range that was searched.</summary>
    [JsonPropertyName("ledger_index_min")]
    public uint? LedgerIndexMin { get; init; }

    /// <summary>The last ledger of the range that was searched.</summary>
    [JsonPropertyName("ledger_index_max")]
    public uint? LedgerIndexMax { get; init; }

    /// <summary>The limit that was asked for, 0 when none was.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <summary>
    /// The transactions. One that cannot be read is a <see cref="XahauTransactionUnknown"/>.
    /// </summary>
    [JsonPropertyName("transactions")]
    public IReadOnlyList<XahauTransactionResponse>? Transactions { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}
