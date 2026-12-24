using System;
using System.Buffers.Binary;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec.Hashing;

namespace Xahau.Utils;

/// <summary>
/// The ids of the ledger objects of Xahau, computed locally. Every method returns 64 upper-case hex digits.
/// </summary>
/// <remarks>
/// <para>Accounts are classic addresses; an X-address is refused. Hashes, keys and namespaces are hex, in either
/// case, with no prefix and of exactly the stated length. A null argument throws
/// <see cref="ArgumentNullException"/>, any other wrong argument throws <see cref="ArgumentException"/>; both name
/// the parameter.</para>
/// <para>An offer, an escrow and a payment channel are numbered by the <c>Sequence</c> (or ticket sequence) of the
/// transaction that created them, except when a hook emitted that transaction or it is time-sequenced: such a
/// transaction has no sequence of its own, and the object is numbered by the id of the transaction. The object then
/// has <c>Sequence</c> 0, where it has the field at all.</para>
/// </remarks>
public static class LedgerIds
{
    private const int HashBytes = 32;
    private const int CurrencyBytes = 20;
    private const int PublicKeyBytes = 33;

    // The characters xahaud allows in a three-character currency code.
    private const string CurrencyCodeCharacters =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789<>(){}[]|?!@#$%^&*";

    // The first two bytes of what is hashed, so that objects made of the same parts do not share an id.
    private enum Space : ushort
    {
        Account = 'a',
        RippleState = 'r',
        Offer = 'o',
        Escrow = 'u',
        SignerList = 'S',
        PayChannel = 'x',
        Hook = 'H',
        HookStateDirectory = 'J',
        HookState = 'v',
        HookDefinition = 'D',
        EmittedTransaction = 'E',
        EmittedDirectory = 'F',
        UriToken = 'U',
        ImportVlSequence = 'I',
        UnlReport = 'R',
        Cron = 'L',
        AppLoader = 'W',
        Manifest = 'M',
        ManifestDirectory = 0x014D,
        Random = 0x526E,
    }

    /// <summary>The id of the <c>AccountRoot</c> of an account.</summary>
    /// <param name="account">The account.</param>
    public static string AccountRoot(string account)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>SignerList</c> of an account.</summary>
    /// <param name="account">The account that the list signs for.</param>
    public static string SignerList(string account)
        => throw new NotImplementedException();

    /// <summary>The id of an <c>Offer</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that placed the offer.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that placed it.</param>
    public static string Offer(string account, uint sequence)
        => throw new NotImplementedException();

    /// <summary>The id of an <c>Offer</c> made by an emitted or time-sequenced transaction.</summary>
    /// <param name="account">The account that placed the offer.</param>
    /// <param name="transactionId">The id of the transaction that placed it.</param>
    public static string Offer(string account, string transactionId)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>RippleState</c> (trust line) of two accounts in a currency.</summary>
    /// <param name="account1">One side of the line.</param>
    /// <param name="account2">The other side; the order of the two does not matter.</param>
    /// <param name="currency">
    /// A code of three characters, or 40 hex digits. <c>XRP</c> is an ordinary code on Xahau.
    /// </param>
    /// <exception cref="ArgumentException">The currency is the native one, which has no trust lines.</exception>
    public static string RippleState(string account1, string account2, string currency)
        => throw new NotImplementedException();

    /// <summary>The id of an <c>Escrow</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that created the escrow.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that created it.</param>
    public static string Escrow(string account, uint sequence)
        => throw new NotImplementedException();

    /// <summary>The id of an <c>Escrow</c> made by an emitted or time-sequenced transaction.</summary>
    /// <param name="account">The account that created the escrow.</param>
    /// <param name="transactionId">The id of the transaction that created it.</param>
    public static string Escrow(string account, string transactionId)
        => throw new NotImplementedException();

    /// <summary>The id of a <c>PayChannel</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that pays through the channel.</param>
    /// <param name="destination">The account that is paid.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that created it.</param>
    public static string PayChannel(string account, string destination, uint sequence)
        => throw new NotImplementedException();

    /// <summary>The id of a <c>PayChannel</c> made by an emitted or time-sequenced transaction.</summary>
    /// <param name="account">The account that pays through the channel.</param>
    /// <param name="destination">The account that is paid.</param>
    /// <param name="transactionId">The id of the transaction that created it.</param>
    public static string PayChannel(string account, string destination, string transactionId)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>Hook</c> object of an account, which lists the hooks installed on it.</summary>
    /// <param name="account">The account.</param>
    public static string Hook(string account)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>HookDefinition</c> of a hook's code.</summary>
    /// <param name="hookHash">The <c>HookHash</c> of the code, 32 bytes in hex.</param>
    public static string HookDefinition(string hookHash)
        => throw new NotImplementedException();

    /// <summary>The id of one <c>HookState</c> entry.</summary>
    /// <param name="account">The account that holds the state.</param>
    /// <param name="key">
    /// The <c>HookStateKey</c>, 32 bytes in hex. A hook may use a shorter key, which the node pads with zeros on
    /// the left; this method does not pad.
    /// </param>
    /// <param name="ns">The namespace, 32 bytes in hex.</param>
    public static string HookState(string account, string key, string ns)
        => throw new NotImplementedException();

    /// <summary>The id of the first page of the <c>DirectoryNode</c> that lists an account's state in a namespace.</summary>
    /// <param name="account">The account that holds the state.</param>
    /// <param name="ns">The namespace, 32 bytes in hex.</param>
    public static string HookStateDirectory(string account, string ns)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>EmittedTxn</c> object that holds a transaction a hook emitted.</summary>
    /// <param name="id">The id of the emitted transaction, 32 bytes in hex.</param>
    public static string EmittedTransaction(string id)
        => throw new NotImplementedException();

    /// <summary>The id of the first page of the <c>DirectoryNode</c> that lists the emitted transactions.</summary>
    public static string EmittedDirectory()
        => throw new NotImplementedException();

    /// <summary>The id of a <c>URIToken</c>.</summary>
    /// <param name="issuer">The account that minted the token.</param>
    /// <param name="uri">The bytes of the token's <c>URI</c>.</param>
    public static string UriToken(string issuer, byte[] uri)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>ImportVLSequence</c> of a validator list publisher.</summary>
    /// <param name="publicKey">The publisher's key, 33 bytes in hex, starting with <c>ED</c>, <c>02</c> or <c>03</c>.</param>
    public static string ImportVlSequence(string publicKey)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>UNLReport</c>, of which a ledger has one.</summary>
    public static string UnlReport()
        => throw new NotImplementedException();

    /// <summary>The id of the <c>Random</c> object, of which a ledger has one.</summary>
    public static string Random()
        => throw new NotImplementedException();

    /// <summary>The id of a <c>Cron</c> object.</summary>
    /// <param name="startTime">The <c>StartTime</c> of the object, in seconds since the Ripple epoch.</param>
    /// <param name="account">
    /// The <c>Owner</c> of the object, or <c>null</c> for the lowest id of that time. No object has that id: it
    /// serves as a bound when the ledger is walked in order.
    /// </param>
    /// <remarks>
    /// The id is not one hash. It is 8 bytes that every <c>Cron</c> shares, the time, and 20 bytes of a hash of the
    /// time and the owner, so that ids of different times sort by time.
    /// </remarks>
    public static string Cron(uint startTime, string? account)
        => throw new NotImplementedException();

    /// <summary>The id of the <c>AppLoader</c> of an account.</summary>
    /// <param name="account">The owner.</param>
    public static string AppLoader(string account)
        => throw new NotImplementedException();

    /// <summary>The id of the on-ledger <c>Manifest</c> of a validator.</summary>
    /// <param name="publicKey">
    /// The master key, the manifest's <c>PublicKey</c>: 33 bytes in hex, starting with <c>ED</c>, <c>02</c> or <c>03</c>.
    /// </param>
    public static string Manifest(string publicKey)
        => throw new NotImplementedException();

    /// <summary>The id of the first page of the <c>DirectoryNode</c> that lists the on-ledger manifests.</summary>
    public static string ManifestDirectory()
        => throw new NotImplementedException();
}
