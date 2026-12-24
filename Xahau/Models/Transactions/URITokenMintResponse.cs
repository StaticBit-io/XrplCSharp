using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Creates a URI token, which the sender owns and issues.</summary>
public sealed class URITokenMintResponse : XahauTransactionResponse
{
    /// <summary>
    /// The URI, 1 to 256 bytes of UTF-8 in hex. An issuer can mint one URI only once while its token exists.
    /// </summary>
    public string? URI { get; init; }

    /// <summary>A 256-bit number in hex that the token keeps, by its name a digest of what the URI names.</summary>
    public string? Digest { get; init; }

    /// <summary>The price at which the token is offered for sale from the start.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The only account that may buy it; it needs <see cref="Amount"/>.</summary>
    public string? Destination { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public URITokenMintFlags? TypeFlags => (URITokenMintFlags?)Flags;
}

/// <summary>The flags of a <c>URITokenMint</c>, and of the token that a <c>Remit</c> mints.</summary>
[Flags]
public enum URITokenMintFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The issuer may burn the token although another account owns it.</summary>
    tfBurnable = 0x00000001,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
