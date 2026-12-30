using System;
using System.Buffers.Binary;

using Xahau.Models.Common;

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
/// <para>An offer, a check, an escrow and a payment channel are numbered by the <c>Sequence</c> (or ticket sequence)
/// of the transaction that created them, except when a hook emitted that transaction: it has no sequence of its own,
/// and the object is numbered by the id of the transaction. The object then has <c>Sequence</c> 0, where it has the
/// field at all. The methods for such objects end in <c>OfEmitted</c>; the id of any other transaction gives them an
/// id that no object has. <c>xahaud</c> numbers the objects of a time-sequenced transaction in the same way, but the
/// amendment that brings such transactions (<c>JsonTx</c>) is not supported by the release this library was made
/// for, so no ledger has one.</para>
/// </remarks>
public static class LedgerIds
{
    private const int HashBytes = 32;
    private const int CurrencyBytes = 20;
    private const int PublicKeyBytes = 33;
    private const int MaxUriBytes = 256;

    // The first two bytes of what is hashed, so that objects made of the same parts do not share an id.
    private enum Space : ushort
    {
        Account = 'a',
        Amendments = 'f',
        Check = 'C',
        DepositPreauth = 'p',
        BookDirectory = 'B',
        DirectoryPage = 'd',
        FeeSettings = 'e',
        LedgerHashes = 's',
        NegativeUnl = 'N',
        Oracle = 0x0152,
        OwnerDirectory = 'O',
        Ticket = 'T',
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
        => Hash(Space.Account, AccountId(account, nameof(account)));

    /// <summary>The id of the <c>SignerList</c> of an account.</summary>
    /// <param name="account">The account that the list signs for.</param>
    public static string SignerList(string account)
        // An account has one list, number 0.
        => Hash(Space.SignerList, AccountId(account, nameof(account)), new byte[4]);

    /// <summary>The id of an <c>Offer</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that placed the offer.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that placed it.</param>
    public static string Offer(string account, uint sequence)
        => Hash(Space.Offer, AccountId(account, nameof(account)), Number(sequence));

    /// <summary>The id of an <c>Offer</c> made by a transaction that a hook emitted.</summary>
    /// <param name="account">The account that placed the offer.</param>
    /// <param name="transactionId">The id of the transaction that placed it.</param>
    public static string OfferOfEmitted(string account, string transactionId)
        => Hash(Space.Offer, AccountId(account, nameof(account)), Hash256(transactionId, nameof(transactionId)));

    /// <summary>The id of a <c>Check</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that wrote the check.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that created it.</param>
    public static string Check(string account, uint sequence)
        => Hash(Space.Check, AccountId(account, nameof(account)), Number(sequence));

    /// <summary>The id of a <c>Check</c> made by a transaction that a hook emitted.</summary>
    /// <param name="account">The account that wrote the check.</param>
    /// <param name="transactionId">The id of the transaction that created it.</param>
    public static string CheckOfEmitted(string account, string transactionId)
        => Hash(Space.Check, AccountId(account, nameof(account)), Hash256(transactionId, nameof(transactionId)));

    /// <summary>The id of a <c>Ticket</c>.</summary>
    /// <param name="account">The account that the ticket belongs to.</param>
    /// <param name="ticketSequence">The <c>TicketSequence</c> of the ticket.</param>
    public static string Ticket(string account, uint ticketSequence)
        => Hash(Space.Ticket, AccountId(account, nameof(account)), Number(ticketSequence));

    /// <summary>The id of the <c>DepositPreauth</c> by which an account authorizes another.</summary>
    /// <param name="account">The account that gives the authorization.</param>
    /// <param name="authorized">The account that is authorized; the order of the two matters.</param>
    public static string DepositPreauth(string account, string authorized)
        => Hash(
            Space.DepositPreauth,
            AccountId(account, nameof(account)),
            AccountId(authorized, nameof(authorized)));

    /// <summary>The id of an <c>Oracle</c>.</summary>
    /// <param name="account">The <c>Owner</c> of the oracle.</param>
    /// <param name="oracleDocumentId">
    /// The <c>OracleDocumentID</c> of the transaction that set it; the object does not repeat it.
    /// </param>
    public static string Oracle(string account, uint oracleDocumentId)
        => Hash(Space.Oracle, AccountId(account, nameof(account)), Number(oracleDocumentId));

    /// <summary>The id of the <c>RippleState</c> (trust line) of two accounts in a currency.</summary>
    /// <param name="account1">One side of the line.</param>
    /// <param name="account2">The other side; the order of the two does not matter.</param>
    /// <param name="currency">
    /// A code of three characters, or 40 hex digits. <c>XRP</c> is an ordinary code on Xahau.
    /// </param>
    /// <exception cref="ArgumentException">The currency is the native one, which has no trust lines.</exception>
    public static string RippleState(string account1, string account2, string currency)
    {
        byte[] low = AccountId(account1, nameof(account1));
        byte[] high = AccountId(account2, nameof(account2));
        if (low.AsSpan().SequenceCompareTo(high) > 0)
            (low, high) = (high, low);

        return Hash(Space.RippleState, low, high, Currency(currency, nameof(currency)));
    }

    /// <summary>The id of an <c>Escrow</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that created the escrow.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that created it.</param>
    public static string Escrow(string account, uint sequence)
        => Hash(Space.Escrow, AccountId(account, nameof(account)), Number(sequence));

    /// <summary>The id of an <c>Escrow</c> made by a transaction that a hook emitted.</summary>
    /// <param name="account">The account that created the escrow.</param>
    /// <param name="transactionId">The id of the transaction that created it.</param>
    public static string EscrowOfEmitted(string account, string transactionId)
        => Hash(Space.Escrow, AccountId(account, nameof(account)), Hash256(transactionId, nameof(transactionId)));

    /// <summary>The id of a <c>PayChannel</c> made by a transaction with a sequence or a ticket.</summary>
    /// <param name="account">The account that pays through the channel.</param>
    /// <param name="destination">The account that is paid.</param>
    /// <param name="sequence">The sequence, or ticket sequence, of the transaction that created it.</param>
    public static string PayChannel(string account, string destination, uint sequence)
        => Hash(
            Space.PayChannel,
            AccountId(account, nameof(account)),
            AccountId(destination, nameof(destination)),
            Number(sequence));

    /// <summary>The id of a <c>PayChannel</c> made by a transaction that a hook emitted.</summary>
    /// <param name="account">The account that pays through the channel.</param>
    /// <param name="destination">The account that is paid.</param>
    /// <param name="transactionId">The id of the transaction that created it.</param>
    public static string PayChannelOfEmitted(string account, string destination, string transactionId)
        => Hash(
            Space.PayChannel,
            AccountId(account, nameof(account)),
            AccountId(destination, nameof(destination)),
            Hash256(transactionId, nameof(transactionId)));

    /// <summary>The id of the <c>Hook</c> object of an account, which lists the hooks installed on it.</summary>
    /// <param name="account">The account.</param>
    public static string Hook(string account)
        => Hash(Space.Hook, AccountId(account, nameof(account)));

    /// <summary>The id of the <c>HookDefinition</c> of a hook's code.</summary>
    /// <param name="hookHash">The <c>HookHash</c> of the code, 32 bytes in hex.</param>
    public static string HookDefinition(string hookHash)
        => Hash(Space.HookDefinition, Hash256(hookHash, nameof(hookHash)));

    /// <summary>The id of one <c>HookState</c> entry.</summary>
    /// <param name="account">The account that holds the state.</param>
    /// <param name="key">
    /// The <c>HookStateKey</c>, 32 bytes in hex. A hook may use a shorter key, which the node pads with zeros on
    /// the left; this method does not pad.
    /// </param>
    /// <param name="ns">The namespace, 32 bytes in hex.</param>
    public static string HookState(string account, string key, string ns)
        => Hash(
            Space.HookState,
            AccountId(account, nameof(account)),
            Hash256(key, nameof(key)),
            Hash256(ns, nameof(ns)));

    /// <summary>The id of a page of the <c>DirectoryNode</c> that lists what an account owns.</summary>
    /// <param name="account">The owner.</param>
    /// <param name="page">
    /// The number of the page, as <c>IndexNext</c> and <c>IndexPrevious</c> give it; 0 is the first page, whose id
    /// is the <c>RootIndex</c> of all of them.
    /// </param>
    public static string OwnerDirectory(string account, ulong page = 0)
        => Page(Digest(Space.OwnerDirectory, AccountId(account, nameof(account))), page);

    /// <summary>The id of a page of the <c>DirectoryNode</c> that lists an account's state in a namespace.</summary>
    /// <param name="account">The account that holds the state.</param>
    /// <param name="ns">The namespace, 32 bytes in hex.</param>
    /// <param name="page">The number of the page; 0 is the first.</param>
    public static string HookStateDirectory(string account, string ns, ulong page = 0)
        => Page(
            Digest(Space.HookStateDirectory, AccountId(account, nameof(account)), Hash256(ns, nameof(ns))),
            page);

    /// <summary>The id of the <c>EmittedTxn</c> object that holds a transaction a hook emitted.</summary>
    /// <param name="id">The id of the emitted transaction, 32 bytes in hex.</param>
    public static string EmittedTransaction(string id)
        => Hash(Space.EmittedTransaction, Hash256(id, nameof(id)));

    /// <summary>The id of a page of the <c>DirectoryNode</c> that lists the emitted transactions.</summary>
    /// <param name="page">The number of the page; 0 is the first.</param>
    public static string EmittedDirectory(ulong page = 0)
        => Page(Digest(Space.EmittedDirectory), page);

    /// <summary>The id of a <c>URIToken</c>.</summary>
    /// <param name="issuer">The account that minted the token.</param>
    /// <param name="uri">The bytes of the token's <c>URI</c>, 1 to 256 of them.</param>
    public static string UriToken(string issuer, byte[] uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        // The node mints no token outside these lengths.
        if (uri.Length is < 1 or > MaxUriBytes)
            throw new ArgumentException($"A URI has 1 to {MaxUriBytes} bytes.", nameof(uri));

        return Hash(Space.UriToken, AccountId(issuer, nameof(issuer)), uri);
    }

    /// <summary>The id of the <c>ImportVLSequence</c> of a validator list publisher.</summary>
    /// <param name="publicKey">The publisher's key, 33 bytes in hex, starting with <c>ED</c>, <c>02</c> or <c>03</c>.</param>
    public static string ImportVlSequence(string publicKey)
        => Hash(Space.ImportVlSequence, PublicKey(publicKey, nameof(publicKey)));

    /// <summary>The id of the <c>UNLReport</c>, of which a ledger has one.</summary>
    public static string UnlReport()
        => Hash(Space.UnlReport);

    /// <summary>The id of the <c>Random</c> object, of which a ledger has one.</summary>
    public static string Random()
        => Hash(Space.Random);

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
    {
        byte[] id = new byte[HashBytes];
        Digest(Space.Cron).AsSpan(0, 8).CopyTo(id);
        BinaryPrimitives.WriteUInt32BigEndian(id.AsSpan(8), startTime);
        if (account is not null)
            Digest(Space.Cron, Number(startTime), AccountId(account, nameof(account))).AsSpan(0, 20).CopyTo(id.AsSpan(12));

        return Convert.ToHexString(id);
    }

    /// <summary>The id of the <c>AppLoader</c> of an account.</summary>
    /// <param name="account">The owner.</param>
    public static string AppLoader(string account)
        => Hash(Space.AppLoader, AccountId(account, nameof(account)));

    /// <summary>The id of the on-ledger <c>Manifest</c> of a validator.</summary>
    /// <param name="publicKey">
    /// The master key, the manifest's <c>PublicKey</c>: 33 bytes in hex, starting with <c>ED</c>, <c>02</c> or <c>03</c>.
    /// </param>
    public static string Manifest(string publicKey)
        => Hash(Space.Manifest, PublicKey(publicKey, nameof(publicKey)));

    /// <summary>The id of a page of the <c>DirectoryNode</c> that lists the on-ledger manifests.</summary>
    /// <param name="page">The number of the page; 0 is the first.</param>
    public static string ManifestDirectory(ulong page = 0)
        => Page(Digest(Space.ManifestDirectory), page);

    /// <summary>The id of the <c>Amendments</c> object, of which a ledger has one.</summary>
    public static string Amendments()
        => Hash(Space.Amendments);

    /// <summary>The id of the <c>FeeSettings</c> object, of which a ledger has one.</summary>
    public static string FeeSettings()
        => Hash(Space.FeeSettings);

    /// <summary>The id of the <c>NegativeUNL</c> object, of which a ledger has one.</summary>
    public static string NegativeUnl()
        => Hash(Space.NegativeUnl);

    /// <summary>The id of the <c>LedgerHashes</c> object that holds the hashes of the latest ledgers.</summary>
    public static string LedgerHashes()
        => Hash(Space.LedgerHashes);

    /// <summary>
    /// The id of the <c>LedgerHashes</c> object that keeps, for good, the hash of every 256th ledger of the 65536
    /// ledgers that <paramref name="ledgerIndex"/> is one of.
    /// </summary>
    /// <param name="ledgerIndex">The index of a ledger.</param>
    public static string LedgerHashes(uint ledgerIndex)
        => Hash(Space.LedgerHashes, Number(ledgerIndex >> 16));

    /// <summary>A page of the directory with this root.</summary>
    internal static string DirectoryPage(string root, ulong page) => Page(Hash256(root, nameof(root)), page);

    /// <summary>
    /// The 48 hex digits with which the directories of a book begin; the other 16 are the price
    /// (<c>Indexes.cpp:114-129</c>). The book of the offers that ask for one asset and give the other.
    /// </summary>
    internal static string BookBase(string paysCurrency, string? paysIssuer, string getsCurrency, string? getsIssuer)
        => Hash(
            Space.BookDirectory,
            Convert.FromHexString(LedgerText.CurrencyBytes(paysCurrency)),
            Convert.FromHexString(LedgerText.CurrencyBytes(getsCurrency)),
            paysIssuer is null ? new byte[CurrencyBytes] : AccountId(paysIssuer, nameof(paysIssuer)),
            getsIssuer is null ? new byte[CurrencyBytes] : AccountId(getsIssuer, nameof(getsIssuer)))[..48];

    // The first page of a directory is at the directory's own id; only the later ones are hashed with their number.
    private static string Page(byte[] root, ulong page)
    {
        if (page == 0)
            return Convert.ToHexString(root);

        byte[] number = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(number, page);
        return Hash(Space.DirectoryPage, root, number);
    }

    private static string Hash(Space space, params byte[][] parts)
        => Convert.ToHexString(Digest(space, parts));

    private static byte[] Digest(Space space, params byte[][] parts)
    {
        int length = 2;
        foreach (byte[] part in parts)
            length += part.Length;

        byte[] input = new byte[length];
        BinaryPrimitives.WriteUInt16BigEndian(input, (ushort)space);
        int offset = 2;
        foreach (byte[] part in parts)
        {
            part.CopyTo(input, offset);
            offset += part.Length;
        }

        return Sha512.Half(input);
    }

    private static byte[] Number(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] AccountId(string address, string parameter)
    {
        ArgumentNullException.ThrowIfNull(address, parameter);
        if (!XrplCodec.IsValidClassicAddress(address))
            throw new ArgumentException("This is not a classic address.", parameter);

        return XrplCodec.DecodeAccountID(address);
    }

    private static byte[] Hash256(string hex, string parameter)
        => Hex(hex, HashBytes, parameter);

    private static byte[] PublicKey(string hex, string parameter)
    {
        byte[] key = Hex(hex, PublicKeyBytes, parameter);
        if (key[0] is not (0xED or 0x02 or 0x03))
            throw new ArgumentException("A public key starts with ED, 02 or 03.", parameter);

        return key;
    }

    private static byte[] Hex(string hex, int length, string parameter)
    {
        ArgumentNullException.ThrowIfNull(hex, parameter);
        if (hex.Length == length * 2)
        {
            bool isHex = true;
            foreach (char c in hex)
                isHex &= char.IsAsciiHexDigit(c);

            if (isHex)
                return Convert.FromHexString(hex);
        }

        throw new ArgumentException($"Expected {length} bytes as {length * 2} hex digits.", parameter);
    }

    private static byte[] Currency(string currency, string parameter)
    {
        ArgumentNullException.ThrowIfNull(currency, parameter);
        byte[] bytes;
        if (currency.Length == 3)
        {
            bytes = new byte[CurrencyBytes];
            for (int i = 0; i < currency.Length; i++)
            {
                if (!LedgerText.CodeCharacters.Contains(currency[i]))
                    throw new ArgumentException("This is not a currency code.", parameter);

                bytes[12 + i] = (byte)currency[i];
            }
        }
        else
        {
            bytes = Hex(currency, CurrencyBytes, parameter);
        }

        if (IsNativeOrReserved(bytes))
            throw new ArgumentException("The native currency XAH has no trust lines.", parameter);

        return bytes;
    }

    // Twenty zero bytes are XAH itself. The node also reserves the code "XAH", in any case of its letters.
    private static bool IsNativeOrReserved(byte[] currency)
    {
        if (currency.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            return true;

        return currency.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0
            && currency.AsSpan(15).IndexOfAnyExcept((byte)0) < 0
            && (currency[12] & 0xDF) == 'X'
            && (currency[13] & 0xDF) == 'A'
            && (currency[14] & 0xDF) == 'H';
    }
}
