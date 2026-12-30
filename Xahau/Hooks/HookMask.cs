using System;

using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Hooks;

/// <summary>
/// A set of transaction types as the node keeps it in <c>HookOn</c>, <c>HookOnIncoming</c>, <c>HookOnOutgoing</c> and
/// <c>HookCanEmit</c>: 256 bits, one for each type number.
/// </summary>
/// <remarks>
/// <para>
/// <b>The bits are the wrong way round, and one is the other way round again.</b> A <b>zero</b> bit puts a type into the set;
/// bit 22, <c>SetHook</c>, does so with a one (<c>canHookTT</c>, <c>applyHook.cpp:796-805</c> of <c>xahaud</c>). So 64 zeros
/// mean every type but <c>SetHook</c>. Make a mask from the names of the types and ask <see cref="Triggers"/>; never write
/// the digits by hand.
/// </para>
/// <para>
/// <b>Types that the network gets later</b> make the difference between the two ways. <see cref="RunOn"/> and
/// <see cref="MayEmit"/> name what is in the set: they set the bit of every other number, so such a type stays out.
/// <see cref="RunOnAllExcept"/> and <see cref="MayEmitAllExcept"/> name what is not: every other number has a zero bit, so
/// such a type is in.
/// </para>
/// </remarks>
public sealed class HookMask : IEquatable<HookMask>
{
    private const int Length = 32;

    private readonly byte[] _bits;

    private HookMask(byte[] bits) => _bits = bits;

    /// <summary>
    /// The mask of a hook that runs on these types and on no other. Without a type it runs on nothing. Naming a type twice
    /// changes nothing.
    /// </summary>
    /// <remarks>
    /// <b>A hook that runs on <see cref="XahauTransactionType.SetHook"/> can refuse the transaction that would remove it.</b>
    /// When it refuses every <c>SetHook</c>, no <c>SetHook</c> that you sign can change or delete a hook of the account again.
    /// The exceptions are a <c>SetHook</c> that another hook of the account emits, and an earlier hook of the account that
    /// skips the refusing one; neither helps unless such a hook is installed already. Name <c>SetHook</c> only for code that is known to let you through. In the same way a hook that refuses all
    /// payments blocks the account's payments for as long as it is installed.
    /// </remarks>
    /// <param name="types">The types.</param>
    /// <returns>The mask.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="types"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">A type is <see cref="XahauTransactionType.Unknown"/> or no type at all.</exception>
    public static HookMask RunOn(params XahauTransactionType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        byte[] bits = new byte[Length];
        bits.AsSpan().Fill(0xFF);
        Flip(bits, XahauTransactionType.SetHook);
        foreach (XahauTransactionType type in types)
        {
            Require(type, nameof(types));
            bool isSetHook = type == XahauTransactionType.SetHook;
            (int index, byte bit) = Place(type);
            bits[index] = isSetHook ? (byte)(bits[index] | bit) : (byte)(bits[index] & ~bit);
        }
        return new HookMask(bits);
    }

    /// <summary>
    /// The mask of a hook that runs on every type but these, also on the types that the network gets after this library was
    /// made. <see cref="XahauTransactionType.SetHook"/> has to be one of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the mask of a guard.</b> A hook that is to stop money or anything else from leaving has to see every type
    /// that can do it. With <see cref="RunOn"/> and a list of the types of today, a type that the network adds later passes
    /// it by, although nobody decided that.
    /// </para>
    /// <para>
    /// <b>The other side of it:</b> the hook then runs on types that its code does not know. A hook that refuses what it does
    /// not recognise refuses such a type, which is safe and can block what you wanted to do; one that accepts it lets it
    /// through. Read the code for which of the two it is.
    /// </para>
    /// <para>
    /// <b>Why <c>SetHook</c> is named in the call.</b> A hook that runs on it can lock the account, see <see cref="RunOn"/>.
    /// The mask leaves it out, and the call says so: <c>RunOnAllExcept(XahauTransactionType.SetHook)</c>. A hook that is to
    /// run on <c>SetHook</c> too cannot be made with this method.
    /// </para>
    /// </remarks>
    /// <param name="types">The types it does not run on, <see cref="XahauTransactionType.SetHook"/> among them.</param>
    /// <returns>The mask.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="types"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <c>SetHook</c> is not among them, or a type is <see cref="XahauTransactionType.Unknown"/> or no type at all.
    /// </exception>
    public static HookMask RunOnAllExcept(params XahauTransactionType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (Array.IndexOf(types, XahauTransactionType.SetHook) < 0)
        {
            throw new ArgumentException(
                "SetHook has to be among the types that are left out: a hook that runs on it can refuse its own removal.",
                nameof(types));
        }

        // All zeros: every number is in but SetHook, whose bit says the opposite.
        byte[] bits = new byte[Length];
        foreach (XahauTransactionType type in types)
        {
            Require(type, nameof(types));
            if (type == XahauTransactionType.SetHook)
                continue;
            (int index, byte bit) = Place(type);
            bits[index] |= bit;
        }
        return new HookMask(bits);
    }

    /// <summary>
    /// The mask for <c>HookCanEmit</c> of a hook that may emit every type but these, also those the network gets later. It is
    /// the encoding of <see cref="RunOnAllExcept"/>, and <see cref="XahauTransactionType.SetHook"/> has to be among the types
    /// here too.
    /// </summary>
    /// <remarks>
    /// Without a <c>HookCanEmit</c> a hook may emit <c>SetHook</c> and so change the hooks of the account;
    /// <c>MayEmitAllExcept(XahauTransactionType.SetHook)</c> takes that away and nothing else. To allow a few types only, use
    /// <see cref="MayEmit"/>: it also keeps out what the network adds later.
    /// </remarks>
    /// <param name="types">The types it may not emit, <c>SetHook</c> among them.</param>
    /// <returns>The mask.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="types"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <c>SetHook</c> is not among them, or a type is <see cref="XahauTransactionType.Unknown"/> or no type at all.
    /// </exception>
    public static HookMask MayEmitAllExcept(params XahauTransactionType[] types) => RunOnAllExcept(types);

    /// <summary>
    /// The mask for <c>HookCanEmit</c>: the hook may emit these types and no other. It is the same encoding as
    /// <see cref="RunOn"/> has, and <see cref="Triggers"/> then says whether the hook may emit a type.
    /// </summary>
    /// <param name="types">The types; none means that it may emit nothing.</param>
    /// <returns>The mask.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="types"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">A type is <see cref="XahauTransactionType.Unknown"/> or no type at all.</exception>
    public static HookMask MayEmit(params XahauTransactionType[] types) => RunOn(types);

    /// <summary>A mask as the ledger or <c>account_info</c> has it, such as <see cref="Models.Common.InstalledHook.HookOn"/>.</summary>
    /// <param name="hex">64 hex digits, in either case.</param>
    /// <returns>The mask.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hex"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">It is not 64 hex digits.</exception>
    public static HookMask Parse(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        return hex.Length == 2 * Length && HexText.Bytes(hex) is byte[] bits
            ? new HookMask(bits)
            : throw new ArgumentException("A mask is 64 hex digits.", nameof(hex));
    }

    /// <summary>Whether a type is in the set: the hook runs on it, or for <c>HookCanEmit</c> may emit it.</summary>
    /// <param name="type">The type.</param>
    /// <returns><c>true</c> when it is in the set.</returns>
    /// <exception cref="ArgumentException">
    /// The type is <see cref="XahauTransactionType.Unknown"/> or no type at all: the mask has a bit for numbers this library
    /// does not know, but it cannot say which type that is.
    /// </exception>
    public bool Triggers(XahauTransactionType type)
    {
        Require(type, nameof(type));
        (int index, byte bit) = Place(type);
        bool isSet = (_bits[index] & bit) != 0;
        return type == XahauTransactionType.SetHook ? isSet : !isSet;
    }

    /// <summary>The 64 hex digits of the ledger, in upper case.</summary>
    public override string ToString() => Convert.ToHexString(_bits);

    /// <inheritdoc />
    public bool Equals(HookMask? other) => other is not null && _bits.AsSpan().SequenceEqual(other._bits);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as HookMask);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        HashCode code = new();
        code.AddBytes(_bits);
        return code.ToHashCode();
    }

    private static void Require(XahauTransactionType type, string parameter)
    {
        if (type == XahauTransactionType.Unknown || !Enum.IsDefined(type))
            throw new ArgumentException($"{type} is not a transaction type.", parameter);
    }

    // Bit 0 is the lowest bit of the last byte (UINT256_BIT, include/xrpl/hook/Misc.h:16-27).
    private static (int Index, byte Bit) Place(XahauTransactionType type)
        => (Length - 1 - ((int)type / 8), (byte)(1 << ((int)type % 8)));

    private static void Flip(byte[] bits, XahauTransactionType type)
    {
        (int index, byte bit) = Place(type);
        bits[index] ^= bit;
    }
}
