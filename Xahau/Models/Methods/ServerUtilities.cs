using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary><c>ping</c>: whether the node answers, and as what it takes the caller. The answer is a <see cref="PingResponse"/>.</summary>
public sealed class PingRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public PingRequest()
        : base("ping")
    {
    }
}

/// <summary>The answer to <c>ping</c>. For an ordinary caller it is empty.</summary>
public sealed class PingResponse
{
    /// <summary><c>admin</c>, <c>identified</c> or <c>proxied</c>.</summary>
    [JsonPropertyName("role")]
    public string? Role { get; init; }

    /// <summary>The user name, for an identified caller.</summary>
    [JsonPropertyName("username")]
    public string? Username { get; init; }

    /// <summary>The address the request was forwarded for.</summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; init; }

    /// <summary><c>true</c> when the caller is not limited by load; otherwise <c>null</c>.</summary>
    [JsonPropertyName("unlimited")]
    public bool? Unlimited { get; init; }
}

/// <summary><c>version</c>: the API versions of the node. The answer is a <see cref="VersionResponse"/>.</summary>
public sealed class VersionRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public VersionRequest()
        : base("version")
    {
    }
}

/// <summary>The answer to <c>version</c>.</summary>
public sealed class VersionResponse
{
    /// <summary>The range.</summary>
    [JsonPropertyName("version")]
    public ApiVersionRange? Version { get; init; }
}

/// <summary>
/// Versions of the API. A request without <c>api_version</c> is answered in the old form, with semantic versions as text
/// and a <see cref="Good"/> one; otherwise with numbers.
/// </summary>
public sealed class ApiVersionRange
{
    /// <summary>The oldest.</summary>
    [JsonPropertyName("first")]
    [JsonConverter(typeof(ScalarTextConverter))]
    public string? First { get; init; }

    /// <summary>The recommended one, in the old form only.</summary>
    [JsonPropertyName("good")]
    [JsonConverter(typeof(ScalarTextConverter))]
    public string? Good { get; init; }

    /// <summary>The newest.</summary>
    [JsonPropertyName("last")]
    [JsonConverter(typeof(ScalarTextConverter))]
    public string? Last { get; init; }
}

/// <summary>
/// <c>manifest</c>: the current manifest of a validator or publisher key. The answer is a <see cref="ManifestResponse"/>.
/// </summary>
public sealed class ManifestRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ManifestRequest()
        : base("manifest")
    {
    }

    /// <summary>The master or signing key, in the form of a node public key, starting with <c>n</c>.</summary>
    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }
}

/// <summary>The answer to <c>manifest</c>; only <see cref="Requested"/> when the node has none for the key.</summary>
public sealed class ManifestResponse
{
    /// <summary>The key that was asked for.</summary>
    [JsonPropertyName("requested")]
    public string? Requested { get; init; }

    /// <summary>The manifest in base64.</summary>
    [JsonPropertyName("manifest")]
    public string? Manifest { get; init; }

    /// <summary>What the manifest says.</summary>
    [JsonPropertyName("details")]
    public ManifestDetails? Details { get; init; }
}

/// <summary>What a manifest says.</summary>
public sealed class ManifestDetails
{
    /// <summary>The master key.</summary>
    [JsonPropertyName("master_key")]
    public string? MasterKey { get; init; }

    /// <summary>The key in use for signing.</summary>
    [JsonPropertyName("ephemeral_key")]
    public string? EphemeralKey { get; init; }

    /// <summary>The number of the manifest.</summary>
    [JsonPropertyName("seq")]
    public uint? Sequence { get; init; }

    /// <summary>The domain of the operator.</summary>
    [JsonPropertyName("domain")]
    public string? Domain { get; init; }
}

/// <summary>
/// <c>channel_verify</c>: whether a signature authorizes an amount from a payment channel. The answer is a
/// <see cref="ChannelVerifyResponse"/>.
/// </summary>
public sealed class ChannelVerifyRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ChannelVerifyRequest()
        : base("channel_verify")
    {
    }

    /// <summary>The public key of the channel, as an account public key or in hex.</summary>
    [JsonPropertyName("public_key")]
    public string? PublicKey { get; set; }

    /// <summary>The id of the channel.</summary>
    [JsonPropertyName("channel_id")]
    public string? ChannelId { get; set; }

    /// <summary>The amount the signature is for.</summary>
    [JsonPropertyName("amount")]
    public XahauAmount? Amount { get; set; }

    /// <summary>The signature in hex.</summary>
    [JsonPropertyName("signature")]
    public string? Signature { get; set; }
}

/// <summary>The answer to <c>channel_verify</c>.</summary>
public sealed class ChannelVerifyResponse
{
    /// <summary>Whether the signature is valid for the key, channel and amount. It says nothing about the channel.</summary>
    [JsonPropertyName("signature_verified")]
    public bool? SignatureVerified { get; init; }
}

/// <summary>One price oracle.</summary>
public sealed class OracleIdentifier
{
    /// <summary>The account that owns it.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>Its number.</summary>
    [JsonPropertyName("oracle_document_id")]
    public uint? OracleDocumentId { get; set; }
}

/// <summary>
/// <c>get_aggregate_price</c>: statistics of a price over oracles. The answer is a <see cref="GetAggregatePriceResponse"/>.
/// </summary>
public sealed class GetAggregatePriceRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public GetAggregatePriceRequest()
        : base("get_aggregate_price")
    {
    }

    /// <summary>The currency that is priced.</summary>
    [JsonPropertyName("base_asset")]
    public string? BaseAsset { get; set; }

    /// <summary>The currency the price is in.</summary>
    [JsonPropertyName("quote_asset")]
    public string? QuoteAsset { get; set; }

    /// <summary>The oracles, 1 to 200.</summary>
    [JsonPropertyName("oracles")]
    public IReadOnlyList<OracleIdentifier>? Oracles { get; set; }

    /// <summary>
    /// The percentage of prices to leave out at each end for <see cref="GetAggregatePriceResponse.TrimmedSet"/>, 1 to 25.
    /// </summary>
    [JsonPropertyName("trim")]
    public uint? Trim { get; set; }

    /// <summary>Only prices at most this many seconds older than the newest one.</summary>
    [JsonPropertyName("time_threshold")]
    public uint? TimeThreshold { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
    {
        if (json["oracles"] is JsonArray oracles)
        {
            foreach (JsonNode? oracle in oracles)
                XahauAccounts.Classic(oracle, network, "account");
        }
    }
}

/// <summary>The answer to <c>get_aggregate_price</c>. Prices are numbers as the node writes them.</summary>
public sealed class GetAggregatePriceResponse : XahauLedgerResponse
{
    /// <summary>When the newest price was set, in seconds since 1970-01-01T00:00:00Z.</summary>
    [JsonPropertyName("time")]
    public uint? Time { get; init; }

    /// <summary>The statistics of all prices.</summary>
    [JsonPropertyName("entire_set")]
    public AggregatePriceSet? EntireSet { get; init; }

    /// <summary>The statistics without the outliers; <c>null</c> without <c>trim</c>.</summary>
    [JsonPropertyName("trimmed_set")]
    public AggregatePriceSet? TrimmedSet { get; init; }

    /// <summary>The median.</summary>
    [JsonPropertyName("median")]
    public string? Median { get; init; }
}

/// <summary>Statistics of a set of prices.</summary>
public sealed class AggregatePriceSet
{
    /// <summary>The average.</summary>
    [JsonPropertyName("mean")]
    public string? Mean { get; init; }

    /// <summary>How many prices.</summary>
    [JsonPropertyName("size")]
    public uint? Size { get; init; }

    /// <summary>The standard deviation.</summary>
    [JsonPropertyName("standard_deviation")]
    public string? StandardDeviation { get; init; }
}
