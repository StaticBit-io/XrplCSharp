using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>pwa_validate</c>: whether a document that a host served is the current app loader of an account, judged against the
/// validated ledger. The answer is a <see cref="PwaValidateResponse"/>.
/// </summary>
public sealed class PwaValidateRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public PwaValidateRequest()
        : base("pwa_validate")
    {
    }

    /// <summary>The account whose loader it is meant to be.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>SHA-512Half of the bytes that were served, 64 hex digits.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }

    /// <summary>
    /// The host that served them. When given, the <c>Domain</c> of the account has to be it or a parent of it; case does
    /// not matter.
    /// </summary>
    [JsonPropertyName("domain")]
    public string? Domain { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>The answer to <c>pwa_validate</c>.</summary>
public sealed class PwaValidateResponse
{
    /// <summary>The index of the validated ledger that was looked at.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>Whether the document is the current loader of the account, and the host endorsed if one was given.</summary>
    [JsonPropertyName("valid")]
    public bool? Valid { get; init; }

    /// <summary>
    /// Why not: <c>no loader</c>, <c>hash mismatch</c> or <c>domain not endorsed by account</c>; <c>null</c> when
    /// <see cref="Valid"/>.
    /// </summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    /// <summary>The sequence of the loader of the account; <c>null</c> when it has none.</summary>
    [JsonPropertyName("app_loader_sequence")]
    public uint? AppLoaderSequence { get; init; }
}
