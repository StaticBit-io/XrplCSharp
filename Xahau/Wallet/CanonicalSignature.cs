using System;

namespace Xahau.Wallet;

/// <summary>
/// The one form of a signature that a node takes. Another one can verify as well: with a secp256k1 signature (r, s) so does
/// (r, n - s). The amendment <c>RequireFullyCanonicalSig</c> refuses those (<c>apply.cpp:188-191</c>).
/// </summary>
internal static class CanonicalSignature
{
    private const int Ed25519Length = 64;

    /// <summary>The order of the group of secp256k1.</summary>
    private static readonly byte[] Order =
        Convert.FromHexString("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141");

    /// <summary>Half of it, rounded down: the largest s.</summary>
    private static readonly byte[] HalfOrder =
        Convert.FromHexString("7FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF5D576E7357A4501DDFE92F46681B20A0");

    /// <summary>The order of the subgroup of Ed25519, the largest byte first.</summary>
    private static readonly byte[] Ed25519Order =
        Convert.FromHexString("1000000000000000000000000000000014DEF9DEA2F79CD65812631A5CF5D3ED");

    /// <param name="publicKey">The public key in hex.</param>
    /// <param name="signature">The signature.</param>
    internal static bool Is(string publicKey, ReadOnlySpan<byte> signature)
        => publicKey.StartsWith("ED", StringComparison.OrdinalIgnoreCase) ? IsEd25519(signature) : IsSecp256k1(signature);

    /// <summary>The longest signature that a key makes, in bytes: 72 for secp256k1 (<c>PublicKey.cpp:128</c>).</summary>
    internal static int MaxLength(string publicKey)
        => publicKey.StartsWith("ED", StringComparison.OrdinalIgnoreCase) ? Ed25519Length : 72;

    /// <summary><c>ed25519Canonical</c>, <c>PublicKey.cpp:155-172</c>.</summary>
    private static bool IsEd25519(ReadOnlySpan<byte> signature)
    {
        if (signature.Length != Ed25519Length)
            return false;
        Span<byte> s = stackalloc byte[32];
        signature[32..].CopyTo(s);
        s.Reverse();
        return ((ReadOnlySpan<byte>)s).SequenceCompareTo(Ed25519Order) < 0;
    }

    /// <summary><c>ecdsaCanonicality</c>, <c>PublicKey.cpp:113-152</c>.</summary>
    private static bool IsSecp256k1(ReadOnlySpan<byte> signature)
    {
        if (signature.Length is < 8 or > 72 || signature[0] != 0x30 || signature[1] != signature.Length - 2)
            return false;
        ReadOnlySpan<byte> rest = signature[2..];
        return TryReadPart(ref rest, out ReadOnlySpan<byte> r)
            && TryReadPart(ref rest, out ReadOnlySpan<byte> s)
            && rest.IsEmpty
            && Compare(r, Order) < 0
            && Compare(s, HalfOrder) <= 0;
    }

    /// <summary><c>sigPart</c>, <c>PublicKey.cpp:53-76</c>: a positive number without padding.</summary>
    private static bool TryReadPart(ref ReadOnlySpan<byte> rest, out ReadOnlySpan<byte> number)
    {
        number = default;
        if (rest.Length < 3 || rest[0] != 0x02)
            return false;
        int length = rest[1];
        if (length is < 1 or > 33 || length > rest.Length - 2)
            return false;
        ReadOnlySpan<byte> bytes = rest.Slice(2, length);
        if ((bytes[0] & 0x80) != 0 || (bytes[0] == 0 && (length == 1 || (bytes[1] & 0x80) == 0)))
            return false;
        number = bytes[0] == 0 ? bytes[1..] : bytes;
        rest = rest[(2 + length)..];
        return true;
    }

    /// <summary>Compares a number without leading zeros with one of 32 bytes.</summary>
    private static int Compare(ReadOnlySpan<byte> number, ReadOnlySpan<byte> limit)
        => number.Length != limit.Length ? number.Length.CompareTo(limit.Length) : number.SequenceCompareTo(limit);
}
