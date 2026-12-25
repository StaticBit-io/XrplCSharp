using System;
using System.Globalization;

namespace Xahau.Models.Methods;

/// <summary>
/// Which ledger a request is about: one by its index or hash, or the validated, the last closed or the open one.
/// </summary>
/// <remarks>
/// Where a request has none, the node takes the open ledger for almost every method. It is not final: ask for
/// <see cref="Validated"/> to read what cannot change any more, and look at the member <c>validated</c> of the answer.
/// </remarks>
public sealed record XahauLedgerSpecifier
{
    private XahauLedgerSpecifier(uint? index, string? hash, string? name)
    {
        LedgerIndex = index;
        LedgerHash = hash;
        Name = name;
    }

    /// <summary>The newest ledger that the network has agreed on.</summary>
    public static XahauLedgerSpecifier Validated { get; } = new(null, null, "validated");

    /// <summary>The newest ledger the node has closed, which the network may not have agreed on.</summary>
    public static XahauLedgerSpecifier Closed { get; } = new(null, null, "closed");

    /// <summary>The open ledger, which still changes.</summary>
    public static XahauLedgerSpecifier Current { get; } = new(null, null, "current");

    /// <summary>The index, when the ledger is given by it.</summary>
    public uint? LedgerIndex { get; }

    /// <summary>The hash, when the ledger is given by it.</summary>
    public string? LedgerHash { get; }

    /// <summary><c>validated</c>, <c>closed</c> or <c>current</c>, when the ledger is given by name.</summary>
    public string? Name { get; }

    /// <summary>The ledger with this index.</summary>
    public static XahauLedgerSpecifier Index(uint index) => new(index, null, null);

    /// <summary>The ledger with this hash, 64 hex digits.</summary>
    /// <exception cref="ArgumentException"><paramref name="hash"/> is null or empty.</exception>
    public static XahauLedgerSpecifier Hash(string hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(hash);
        return new XahauLedgerSpecifier(null, hash, null);
    }

    /// <summary>The index, the hash or the name.</summary>
    public override string ToString() => LedgerHash ?? Name ?? LedgerIndex!.Value.ToString(CultureInfo.InvariantCulture);
}
