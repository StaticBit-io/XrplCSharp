using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;
using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>Creates a URI token, which the sender owns and is the issuer of. It can be offered for sale at once.</summary>
/// <remarks>
/// <para>
/// <b>The id</b> follows from the issuer and the URI alone, so it is known before the transaction is validated:
/// <c>LedgerIds.UriToken(account, Convert.FromHexString(mint.URI))</c> with the classic address, see
/// <see cref="LedgerIds.UriToken"/>. While the token exists, the same account cannot mint the URI again
/// (<c>tecDUPLICATE</c>). After it is burned it can, and the new token has the same id with whatever digest, price and flags
/// the new transaction gives it.
/// </para>
/// <para>
/// <b>Minting cannot be undone for the account.</b> From the first token on the ledger does not let it be deleted, also after
/// every token is burned. <c>AccountDelete</c> is not enabled on the main network at present; the mark stays all the same.
/// </para>
/// <para>
/// <b>If you buy tokens:</b> anybody can mint a token with the URI of another one. It is a different token with a different
/// id, and only <see cref="Ledger.URITokenEntry.Issuer"/> tells them apart.
/// </para>
/// </remarks>
public sealed record URITokenMint : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.URITokenMint;

    /// <summary>The URI, 1 to 256 bytes of UTF-8 in hex. <see cref="UriFromText"/> makes it from a text.</summary>
    public required string URI { get; init; }

    /// <summary>
    /// <see cref="URI"/> as text, which is the same value; <c>null</c> when it is not valid UTF-8. <see cref="URI"/> is
    /// required, so an initializer takes <see cref="UriFromText"/>; this member is for reading and for <c>with</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException">It is set to <c>null</c>.</exception>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? URIText
    {
        get => HexText.Decode(URI);
        init => URI = UriFromText(value!);
    }

    /// <summary>256 bits in hex that the token keeps for ever, by its name a digest of what the URI names.</summary>
    public string? Digest { get; init; }

    /// <summary>
    /// The price at which the token is offered for sale from the start. Without a <see cref="Destination"/> anybody can buy it,
    /// and the price is above zero.
    /// </summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>
    /// The only account that may buy it, at <see cref="Amount"/>, which may then be zero. The node does not check that the
    /// account exists. Its hooks can refuse the mint.
    /// </summary>
    public string? Destination { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name.</summary>
    /// <remarks>
    /// With <see cref="URITokenMintFlags.tfBurnable"/> <b>the issuer can destroy the token at any time, whoever owns it</b>, and
    /// his hooks can refuse its sale and its transfer. It cannot be changed later. Look at
    /// <see cref="Ledger.URITokenEntry.EntryFlags"/> before you buy.
    /// </remarks>
    [JsonIgnore]
    public URITokenMintFlags? TypeFlags
    {
        get => (URITokenMintFlags?)Flags;
        init => Flags = (uint?)value;
    }

    /// <summary>The bytes of a text in UTF-8, as hex, for <see cref="URI"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    public static string UriFromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return HexText.Encode(text);
    }
}
