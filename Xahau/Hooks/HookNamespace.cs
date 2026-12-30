using System;
using System.Security.Cryptography;
using System.Text;

using Xahau.Utils;

namespace Xahau.Hooks;

/// <summary>
/// The 32 bytes that keep the state of one hook of an account apart from that of others. Two hooks of an account with the
/// same namespace share their state.
/// </summary>
public sealed class HookNamespace : IEquatable<HookNamespace>
{
    private const int Length = 32;

    private readonly string _hex;

    private HookNamespace(string hex) => _hex = hex;

    /// <summary>A namespace of these bytes.</summary>
    /// <param name="value">32 bytes.</param>
    /// <returns>The namespace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">It does not have 32 bytes; nothing is padded or cut.</exception>
    public static HookNamespace FromBytes(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length == Length
            ? new HookNamespace(Convert.ToHexString(value))
            : throw new ArgumentException($"A namespace has {Length} bytes.", nameof(value));
    }

    /// <summary>
    /// SHA-256 of the UTF-8 bytes of a text. It is what <c>hexNamespace</c> of <c>hooks-toolkit-ts</c> and
    /// <c>hex_namespace</c> of <c>hooks-toolkit-py</c> make of a name, and what the hooks builder does. The node knows no
    /// names, and there are other ways to make a namespace of one, so use the way the hook's author used.
    /// </summary>
    /// <param name="text">The name, taken as it is: no trimming, no change of case.</param>
    /// <returns>The namespace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    public static HookNamespace FromTextSha256(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return FromBytes(SHA256.HashData(Convert.FromHexString(HexText.Encode(text))));
    }

    /// <summary>A namespace as the ledger has it.</summary>
    /// <param name="hex">64 hex digits, in either case.</param>
    /// <returns>The namespace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hex"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">It is not 64 hex digits.</exception>
    public static HookNamespace Parse(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        return hex.Length == 2 * Length && HexText.Bytes(hex) is byte[] bytes
            ? FromBytes(bytes)
            : throw new ArgumentException("A namespace is 64 hex digits.", nameof(hex));
    }

    /// <summary>The 64 hex digits, in upper case.</summary>
    public override string ToString() => _hex;

    /// <inheritdoc />
    public bool Equals(HookNamespace? other) => other is not null && string.Equals(_hex, other._hex, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as HookNamespace);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_hex);
}
