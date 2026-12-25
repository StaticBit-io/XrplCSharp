using System.Collections.Generic;

using Xahau.Models.Common;

namespace Xahau.Imports;

/// <summary>
/// What an <c>Import</c> writes into the keys of the account on Xahau, from a successful <c>SetRegularKey</c> or
/// <c>SignerListSet</c> of the XRP Ledger. <b>Whoever holds these keys then controls the account on Xahau,</b> whatever keys the
/// account had there before.
/// </summary>
/// <remarks>
/// <b>Who can import.</b> The node does not check the signature of an <c>Import</c> against the keys of the account on Xahau
/// (<c>Transactor.cpp:1101-1105</c>): it asks that the <c>Import</c> is signed with the key of the transaction in the proof
/// (<c>Import.cpp:291-342</c>). So a key that could sign that transaction on the XRP Ledger can change the keys on Xahau, also
/// after they were replaced there, as long as the transaction is newer than the last one imported.
/// </remarks>
public sealed class ImportedKeys
{
    internal ImportedKeys()
    {
    }

    /// <summary>The regular key that the account gets; <c>null</c> when none is set.</summary>
    public string? RegularKey { get; internal init; }

    /// <summary>Whether the regular key of the account on Xahau is removed.</summary>
    public bool RemovesRegularKey { get; internal init; }

    /// <summary>The signers that replace the signer list of the account; empty when no list is set.</summary>
    public IReadOnlyList<SignerEntry> Signers { get; internal init; } = [];

    /// <summary>The weight that the signatures of <see cref="Signers"/> have to reach.</summary>
    public uint? SignerQuorum { get; internal init; }

    /// <summary>Whether the signer list of the account on Xahau is removed.</summary>
    public bool RemovesSignerList { get; internal init; }
}
