using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Takes funds from a payment channel, or asks to renew or close it.</summary>
public sealed class PaymentChannelClaimResponse : XahauTransactionResponse
{
    /// <summary>The id of the channel in hex.</summary>
    public string? Channel { get; init; }

    /// <summary>The total that the signature of the claim allows.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The total that the channel has paid after this claim.</summary>
    public XahauAmount? Balance { get; init; }

    /// <summary>The signature of the claim in hex.</summary>
    public string? Signature { get; init; }

    /// <summary>The public key, in hex, that made the signature.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The ids, in hex, of credentials that let the sender pay an account that only takes approved payers.</summary>
    [JsonPropertyName("CredentialIDs")]
    public IReadOnlyList<string>? CredentialIds { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public PaymentChannelClaimFlags? TypeFlags => (PaymentChannelClaimFlags?)Flags;
}

/// <summary>The flags of a <c>PaymentChannelClaim</c>.</summary>
[Flags]
public enum PaymentChannelClaimFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Clear the expiration that a request to close has set.</summary>
    tfRenew = 0x00010000,

    /// <summary>Close the channel, at once or after the settle delay.</summary>
    tfClose = 0x00020000,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
