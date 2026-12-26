using System;
using System.Globalization;

using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Client;

/// <summary>How a transaction will be signed, which its fee depends on, how much the fee may be and how long it can be applied.</summary>
/// <remarks>
/// There is no default for the signature: each of several signers costs one more base fee, and a <c>SetRegularKey</c> can be
/// free when the master key signs it. The rest is set with <c>with</c>:
/// <c>AutofillOptions.SignedBy(key) with { MaxFeeDrops = 5_000_000 }</c>.
/// </remarks>
public sealed record AutofillOptions
{
    internal const uint DefaultDistance = 20;
    private const uint MinDistance = 4;
    private const uint MaxDistance = 200;

    private readonly uint _lastLedgerDistance = DefaultDistance;

    private AutofillOptions(string publicKey, int signers)
    {
        PublicKey = publicKey;
        Signers = signers;
    }

    /// <summary>
    /// The most drops of XAH that the fee may be, 1,000,000 being one XAH. If the transaction costs more,
    /// <see cref="FeeLimitExceededException"/> is thrown; the fee is never cut. <c>null</c>, the default, is 2 XAH, and for a
    /// <c>SetHook</c> with code 500 drops more for each byte of it, which is what the node charges for them. A number here
    /// replaces both. It also holds for a <c>Fee</c> that the transaction has already, which is refused in the same way when it is
    /// higher; with <c>null</c> such a <c>Fee</c> stays, whatever it is.
    /// </summary>
    public ulong? MaxFeeDrops { get; init; }

    /// <summary>
    /// How many ledgers after the open one the <c>LastLedgerSequence</c> is that is filled in; a ledger takes three to four seconds.
    /// 20, the default, is a little more than a minute. Take more when a person has to confirm the transaction. One that the
    /// transaction has already is not changed.
    /// </summary>
    /// <remarks>
    /// <b>At least 4</b>: the node puts a transaction into its queue only if two more ledgers can take it
    /// (<c>minimumLastLedgerBuffer</c>, <c>TxQ.h:160</c>), and one or two can close before it arrives. <b>At most 200</b>: "expired" is
    /// proved by reading every ledger from the submission to the last one, and a node need not keep more than 256
    /// (<c>Config.h:265</c>, <c>SHAMapStoreImp.h:87</c>). A longer time ends as "unknown" there. Who needs one, such as signers in
    /// several places, sets <c>LastLedgerSequence</c> in the transaction.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">It is not from 4 to 200.</exception>
    public uint LastLedgerDistance
    {
        get => _lastLedgerDistance;
        init => _lastLedgerDistance = CheckedDistance(value);
    }

    /// <summary>The key of the only signer in hex; empty with several signers.</summary>
    internal string PublicKey { get; }

    /// <summary>How many signers there are in <c>Signers</c>; 0 with a single signature.</summary>
    internal int Signers { get; }

    /// <summary>One signature with this key, the master key of the account or its regular key.</summary>
    /// <param name="key">The key. Only its public part is read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    public static AutofillOptions SignedBy(LedgerKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return SignedBy(key.PublicKey);
    }

    /// <summary>One signature with the key of this public key, the master key of the account or its regular key.</summary>
    /// <remarks>
    /// Use <see cref="SignedBy(LedgerKey)"/> when you have the key. <b>A secret ed25519 key has the same form as a public one</b>,
    /// 33 bytes that start with ED, so no check can refuse it, and what is given here goes to the node as
    /// <c>SigningPubKey</c> when the fee is asked for. Never give a secret key.
    /// </remarks>
    /// <param name="publicKey">The public key in hex: 33 bytes that start with ED, 02 or 03.</param>
    /// <exception cref="ArgumentNullException"><paramref name="publicKey"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="publicKey"/> is not a public key.</exception>
    public static AutofillOptions SignedBy(string publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        // The value stays out of the message: somebody may have given a seed.
        return HexText.Bytes(publicKey) is { Length: 33 } bytes && (bytes[0] is 0xED or 0x02 or 0x03)
            ? new AutofillOptions(Convert.ToHexString(bytes), 0)
            : throw new ArgumentException(
                "This is not a public key: 33 bytes in hex that start with ED, 02 or 03.", nameof(publicKey));
    }

    /// <summary>Several signatures, made with <see cref="XahauWallet.SignFor(System.Text.Json.Nodes.JsonObject)"/>.</summary>
    /// <param name="signers">
    /// How many accounts will sign, from 1 to 32. With more signatures in the end the fee is too low, and with fewer it is
    /// higher than it has to be.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="signers"/> is not from 1 to 32.</exception>
    public static AutofillOptions MultisignedBy(int signers)
        => signers is >= 1 and <= SigningRules.MaxSigners
            ? new AutofillOptions(string.Empty, signers)
            : throw new ArgumentOutOfRangeException(
                nameof(signers), signers, $"There are from 1 to {SigningRules.MaxSigners} signers.");

    internal static uint CheckedDistance(uint value) => value is >= MinDistance and <= MaxDistance
        ? value
        : throw new ArgumentOutOfRangeException(
            nameof(value), value, $"The last ledger is from {MinDistance} to {MaxDistance} ledgers after the open one.");

    /// <summary>How the transaction is signed, and the limits.</summary>
    public override string ToString()
    {
        // The key stays out: what was given as a public key can be a secret one.
        string signed = Signers == 0 ? "one signature" : $"{Signers} signers";
        string limit = MaxFeeDrops?.ToString(CultureInfo.InvariantCulture) ?? "the default";
        return $"{signed}, fee limit in drops: {limit}, last ledger: {LastLedgerDistance} after the open one";
    }
}
