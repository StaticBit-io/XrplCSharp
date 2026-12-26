using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>
/// <b>XRP that is burned on the XRP Ledger for this is not credited as XAH.</b> Takes over what a transaction did on the XRP
/// Ledger, shown by a proof that its validators signed. See <see cref="Import"/>.
/// </summary>
public sealed class ImportResponse : XahauTransactionResponse
{
    /// <summary>The proof (XPOP): JSON as bytes in hex, up to 512 KiB. It is not the bytes of the transaction.</summary>
    public string? Blob { get; init; }

    /// <summary>
    /// An account whose hooks are told of the import. It is not the sender and has to exist. With it, the account of
    /// the sender has to exist already: an import that creates an account has no <c>Issuer</c>.
    /// </summary>
    public string? Issuer { get; init; }

    /// <summary><see cref="Blob"/> as text, decoded at every call; <c>null</c> when it is not valid UTF-8.</summary>
    public string? GetBlobText() => HexText.Decode(Blob);
}
