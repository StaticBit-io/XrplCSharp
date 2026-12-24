using Xahau.Models.Common;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>The node serves another network than the client is for. Nothing but <c>server_info</c> was sent to it.</summary>
/// <remarks>
/// The client has stopped and does not reconnect. Everybody who waited for the connection and every later request gets
/// this exception, until <see cref="IXahauClient.Connect"/> or <c>ChangeServer</c> is called.
/// </remarks>
public sealed class NetworkMismatchException : SessionRejectedException
{
    /// <summary>Creates the exception from what the node said about itself.</summary>
    /// <param name="expected">The id of the network the client is for.</param>
    /// <param name="actual">The <c>network_id</c> of the node; null when it gave none.</param>
    /// <param name="actualNativeCurrency">The <c>native_currency_code</c> of the node; null when it gave none.</param>
    public NetworkMismatchException(uint expected, uint? actual, string? actualNativeCurrency)
        : base(Describe(expected, actual, actualNativeCurrency))
    {
        Expected = expected;
        Actual = actual;
        ActualNativeCurrency = actualNativeCurrency;
    }

    /// <summary>The id of the network the client is for.</summary>
    public uint Expected { get; }

    /// <summary>The id the node gave; null when it gave none, as many nodes of the XRP Ledger do.</summary>
    public uint? Actual { get; }

    /// <summary>The native currency the node gave; null when it gave none.</summary>
    public string? ActualNativeCurrency { get; }

    private static string Describe(uint expected, uint? actual, string? currency) =>
        $"This client is for network {expected} with the native currency {LedgerText.NativeCode}. The node says: network "
        + $"{actual?.ToString() ?? "not given"}, native currency {currency ?? "not given"}.";
}
