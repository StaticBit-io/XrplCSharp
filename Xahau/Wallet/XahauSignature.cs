namespace Xahau.Wallet;

/// <summary>A signed transaction.</summary>
/// <param name="Blob">Its bytes in hex, which is what <c>submit</c> takes as <c>tx_blob</c>.</param>
/// <param name="Hash">
/// The id of the transaction with these bytes. For one part of a multisignature it is the id of the part and not of the
/// transaction that is sent: <see cref="XahauWallet.Combine"/> gives that one.
/// </param>
public sealed record XahauSignature(string Blob, string Hash)
{
    /// <summary>The hash only: whoever has the bytes can submit them, so they do not belong into a log.</summary>
    public override string ToString() => $"{nameof(XahauSignature)} {{ {nameof(Hash)} = {Hash} }}";
}
