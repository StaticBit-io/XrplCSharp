using System.Collections.Generic;

using Xahau.Json.Converters;
using Xahau.Models.Common;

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
