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
        : this(expected, actual, actualNativeCurrency, currencyIsNotText: false)
    {
    }

    internal NetworkMismatchException(uint expected, uint? actual, string? actualNativeCurrency, bool currencyIsNotText)
        : base(Describe(expected, actual, currencyIsNotText ? "it gives its native currency as something that is not a text"
            : actualNativeCurrency is null ? "it does not name its native currency"
            : $"its native currency is {actualNativeCurrency}"))
    {
        Expected = expected;
        Actual = actual;
        ActualNativeCurrency = actualNativeCurrency;
    }

    /// <summary>The id of the network the client is for.</summary>
    public uint Expected { get; }

    /// <summary>The id the node gave; null when it gave none, as many nodes of the XRP Ledger do.</summary>
    public uint? Actual { get; }

    /// <summary>
    /// The native currency the node gave; null when it gave none, or something that is not a text. The message says which.
    /// </summary>
    /// <remarks>
    /// Without one a node is still accepted for <see cref="XahauNetwork.Mainnet"/> and <see cref="XahauNetwork.Testnet"/>:
    /// a gateway in front of it may drop the member, as the public one of the main network does.
    /// </remarks>
    public string? ActualNativeCurrency { get; }

    private static string Describe(uint expected, uint? actual, string currency) =>
        $"This client is for network {expected} with the native currency {LedgerText.NativeCode}. The node "
        + $"{(actual is uint id ? $"is of network {id}" : "does not say of which network it is")}, and {currency}.";
}
