using System;

using Xrpl.BinaryCodec.Hashing;

namespace Xahau.Hooks;

/// <summary>Hashes of hooks. The ledger ids of hook objects are in <see cref="Utils.LedgerIds"/>.</summary>
public static class HookHashes
{
    /// <summary>
    /// The <c>HookHash</c> of code: SHA-512Half of the WebAssembly module, with no prefix (<c>SetHook.cpp:1832</c> of
    /// <c>xahaud</c>). It is the same for every account that has the code.
    /// </summary>
    /// <param name="wasm">The module, as it stands in <c>CreateCode</c>.</param>
    /// <returns>64 upper-case hex digits.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="wasm"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">It is empty, which creates no hook but deletes one.</exception>
    public static string OfCode(byte[] wasm)
    {
        ArgumentNullException.ThrowIfNull(wasm);
        if (wasm.Length == 0)
            throw new ArgumentException("Empty code is not a hook.", nameof(wasm));
        return Convert.ToHexString(Sha512.Half(wasm));
    }
}
