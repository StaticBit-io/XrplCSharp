using System.Collections.Generic;

using Xahau.Json.Converters;

namespace Xahau.Models.Transactions;

/// <summary>Sets or removes the list of accounts that can sign together for the sender.</summary>
public sealed class SignerListSetResponse : XahauTransactionResponse
{
    /// <summary>The weight that signatures have to reach together; 0 removes the list.</summary>
    public uint? SignerQuorum { get; init; }

    /// <summary>The signers and their weights.</summary>
    [WrappedList("SignerEntry")]
    public IReadOnlyList<SignerEntry>? SignerEntries { get; init; }
}

/// <summary>One member of a signer list.</summary>
public sealed class SignerEntry
{
    /// <summary>The address of the signer.</summary>
    public string? Account { get; init; }

    /// <summary>What the signature of this signer counts toward the quorum.</summary>
    public ushort? SignerWeight { get; init; }

    /// <summary>A 256-bit number in hex that the owner of the list may use as it likes.</summary>
    public string? WalletLocator { get; init; }
}
