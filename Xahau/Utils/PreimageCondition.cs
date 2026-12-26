using System;
using System.Security.Cryptography;

namespace Xahau.Utils;

/// <summary>
/// The crypto-condition and the fulfillment of an escrow, of the type PREIMAGE-SHA-256, which is the only one the node takes:
/// the condition holds the SHA-256 of some secret bytes, and the fulfillment holds the bytes.
/// </summary>
/// <remarks>
/// <para>
/// Use 32 bytes from a random generator that is meant for keys, such as <see cref="RandomNumberGenerator.GetBytes(int)"/>.
/// Who can guess them can finish the escrow. Use them for one escrow only: once it is finished, everybody knows them.
/// </para>
/// <para>
/// <b>Store the fulfillment, or the bytes, before you send the <c>EscrowCreate</c>.</b> Nobody can get them back from the
/// condition, and an escrow without <c>CancelAfter</c> whose fulfillment is lost keeps the money unless the destination
/// cancels it.
/// </para>
/// </remarks>
public sealed class PreimageCondition
{
    /// <summary>The most bytes the node takes, <c>PreimageSha256.h</c>.</summary>
    public const int MaxPreimageBytes = 128;

    /// <summary><c>Condition::maxSerializedCondition</c>.</summary>
    private const int MaxConditionBytes = 128;

    /// <summary><c>Fulfillment::maxSerializedFulfillment</c>.</summary>
    private const int MaxFulfillmentBytes = 256;

    private const int HashBytes = 32;

    // DER identifiers: context-specific, the first two bits; constructed, the third; then the number of the tag.
    private const byte Constructed0 = 0xA0;
    private const byte Primitive0 = 0x80;
    private const byte Primitive1 = 0x81;

    private PreimageCondition(string condition, string fulfillment)
    {
        Condition = condition;
        Fulfillment = fulfillment;
    }

    /// <summary>For <c>EscrowCreate.Condition</c> and <c>EscrowFinish.Condition</c>, in hex.</summary>
    public string Condition { get; }

    /// <summary>For <c>EscrowFinish.Fulfillment</c>, in hex. It contains the secret bytes.</summary>
    public string Fulfillment { get; }

    /// <summary>Makes the pair for some secret bytes.</summary>
    /// <param name="preimage">From 1 to <see cref="MaxPreimageBytes"/> bytes; see the remarks of the class.</param>
    /// <exception cref="ArgumentException">
    /// There are no bytes, so that everybody could fulfil the condition, or there are more than the node takes.
    /// </exception>
    public static PreimageCondition FromPreimage(ReadOnlySpan<byte> preimage)
    {
        // The node takes an empty one, but everybody knows it, so it guards nothing.
        if (preimage.Length is 0 or > MaxPreimageBytes)
            throw new ArgumentException($"A preimage has from 1 to {MaxPreimageBytes} bytes.", nameof(preimage));

        // The cost, a DER integer: the length of the preimage, with a zero byte in front when the top bit is set.
        ReadOnlySpan<byte> cost = preimage.Length < 0x80 ? [(byte)preimage.Length] : [0, (byte)preimage.Length];
        byte[] condition = Element(
            Constructed0, [.. Element(Primitive0, SHA256.HashData(preimage)), .. Element(Primitive1, cost)]);
        byte[] fulfillment = Element(Constructed0, Element(Primitive0, preimage));
        return new PreimageCondition(Convert.ToHexString(condition), Convert.ToHexString(fulfillment));
    }

    /// <summary>The condition only: the fulfillment is a secret and does not belong into a log.</summary>
    public override string ToString() => Condition;

    /// <summary>
    /// A pair that fits together like the given one and has its form and its lengths, for other bytes: random ones, so that nothing
    /// about the given ones can be told from them. A fulfillment without any bytes, which the node takes, gives itself: everybody
    /// knows it, so there is nothing to hide, and there is no other of its length.
    /// </summary>
    /// <exception cref="ArgumentException">One of the two is nothing that the node can read.</exception>
    internal static (string Condition, string Fulfillment) StandIn(ReadOnlySpan<byte> condition, ReadOnlySpan<byte> fulfillment)
    {
        if (!TryReadCondition(condition, out _, out ReadOnlySpan<byte> fingerprint)
            || !TryReadFulfillment(fulfillment, out ReadOnlySpan<byte> preimage))
        {
            throw new ArgumentException("It is no condition with its fulfillment.");
        }

        // What stands around the two is kept: the node takes a length that is written longer than needed.
        condition.Overlaps(fingerprint, out int hashAt);
        byte[] open = condition.ToArray();
        byte[] other = fulfillment.ToArray();
        Span<byte> bytes = other.AsSpan(other.Length - preimage.Length);
        // Of a single byte the same can come more than once.
        while (preimage.Length > 0 && bytes.SequenceEqual(preimage))
            RandomNumberGenerator.Fill(bytes);
        SHA256.HashData(bytes, open.AsSpan(hashAt, HashBytes));
        return (Convert.ToHexString(open), Convert.ToHexString(other));
    }

    /// <summary>
    /// Reads a condition as <c>Condition::deserialize</c> does (<c>Condition.cpp</c>): what it refuses, the node refuses.
    /// </summary>
    internal static bool TryReadCondition(ReadOnlySpan<byte> data, out int cost, out ReadOnlySpan<byte> fingerprint)
    {
        cost = 0;
        fingerprint = default;
        if (!TryReadHeader(ref data, out byte identifier, out ulong length) || identifier != Constructed0
            || data.Length > MaxConditionBytes || length != (ulong)data.Length)
        {
            return false;
        }
        if (!TryReadHeader(ref data, out identifier, out length) || identifier != Primitive0
            || length != HashBytes || data.Length < HashBytes)
        {
            return false;
        }
        fingerprint = data[..HashBytes];
        data = data[HashBytes..];

        // der::parseInteger of an unsigned number: up to 5 bytes, not negative, and the fifth from the right is zero.
        if (!TryReadHeader(ref data, out identifier, out length) || identifier != Primitive1
            || data.IsEmpty || length != (ulong)data.Length || length > 5 || (data[0] & 0x80) != 0 || (length == 5 && data[0] != 0))
        {
            return false;
        }
        ulong value = 0;
        foreach (byte next in data)
            value = (value << 8) | next;
        if (value > MaxPreimageBytes)
            return false;
        cost = (int)value;
        return true;
    }

    /// <summary>Reads a fulfillment as <c>Fulfillment::deserialize</c> does (<c>Fulfillment.cpp</c>).</summary>
    internal static bool TryReadFulfillment(ReadOnlySpan<byte> data, out ReadOnlySpan<byte> preimage)
    {
        preimage = default;
        if (!TryReadHeader(ref data, out byte identifier, out ulong length) || identifier != Constructed0
            || length != (ulong)data.Length || length > MaxFulfillmentBytes)
        {
            return false;
        }
        if (!TryReadHeader(ref data, out identifier, out length) || identifier != Primitive0
            || length != (ulong)data.Length || data.Length > MaxPreimageBytes)
        {
            return false;
        }
        preimage = data;
        return true;
    }

    /// <summary>
    /// <c>der::parsePreamble</c> (<c>utils.h</c>). Like the node it takes a length that is written longer than needed.
    /// </summary>
    private static bool TryReadHeader(ref ReadOnlySpan<byte> data, out byte identifier, out ulong length)
    {
        identifier = 0;
        length = 0;
        if (data.Length < 2)
            return false;
        identifier = data[0];
        length = data[1];
        data = data[2..];
        if ((length & 0x80) == 0)
            return true;

        int count = (int)length & 0x7F;
        if (count == 0 || count > sizeof(ulong) || count > data.Length)
            return false;
        length = 0;
        foreach (byte next in data[..count])
            length = (length << 8) | next;
        data = data[count..];
        return length != 0;
    }

    /// <summary>An element of at most 255 bytes, which is enough for everything here.</summary>
    private static byte[] Element(byte identifier, ReadOnlySpan<byte> content)
        => content.Length < 0x80
            ? [identifier, (byte)content.Length, .. content]
            : [identifier, 0x81, (byte)content.Length, .. content];
}
