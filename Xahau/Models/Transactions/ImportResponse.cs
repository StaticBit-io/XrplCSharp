using System.Text.Json.Serialization;

using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>Takes over what a transaction did on the XRP Ledger, shown by a proof that its validators signed.</summary>
public sealed class ImportResponse : XahauTransactionResponse
{
    /// <summary>The proof (XPOP): JSON as bytes in hex. It is not the bytes of the transaction.</summary>
    public string? Blob { get; init; }

    /// <summary>The publisher of the validator list that the proof is checked against, when the account is new.</summary>
    public string? Issuer { get; init; }

    /// <summary><see cref="Blob"/> as text; <c>null</c> when it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? BlobText => HexText.Decode(Blob);
}
