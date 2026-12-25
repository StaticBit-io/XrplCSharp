#nullable enable
namespace Xrpl.Client.Exceptions;

/// <summary>
/// A transaction for the Xahau network, or a node of that network, was given to this library, which signs and
/// sends for the XRP Ledger only.
/// </summary>
/// <remarks>
/// <para>
/// Thrown before the transaction is sent. It is also not signed, unless only the node belongs to Xahau and has not said so
/// yet. Xahau uses the same keys and addresses, but its
/// codes for fields and transaction types differ, so a blob made here can mean something else there. Use
/// <c>XahauWallet</c> and <c>XahauClient</c> of the NuGet package <c>Xahau</c>.
/// </para>
/// <para>
/// When the node turns out to be one of Xahau while <c>SubmitAndWait</c> waits for a transaction that was sent
/// earlier, this is the inner exception of a <see cref="TransactionOutcomeUnknownException"/>.
/// </para>
/// <para>
/// Not covered: what is written to the socket directly (<c>Connection.WebsocketSendAsync</c>, or a socket put into
/// <c>Connection.ws</c>), and payment channel claims, whose bytes name no network.
/// </para>
/// </remarks>
public sealed class ForeignNetworkException : XrplException
{
    internal ForeignNetworkException(string message, uint? networkId, string? nativeCurrency)
        : base(message)
    {
        NetworkId = networkId;
        NativeCurrency = nativeCurrency;
    }

    /// <summary>The network id in the transaction, or the one the node reported. Null when the node reported none.</summary>
    public uint? NetworkId { get; }

    /// <summary>The native currency the node reported. Null for a transaction, and when the node reported none.</summary>
    public string? NativeCurrency { get; }
}
