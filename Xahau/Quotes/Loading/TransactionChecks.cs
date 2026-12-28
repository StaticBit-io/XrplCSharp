using System;
using System.Collections.Generic;

using Xahau.Models.Transactions;

using Xrpl.Amounts;

namespace Xahau.Quotes.Loading;

/// <summary>What the node looks at before <c>preclaim</c> of the transaction type.</summary>
internal static class TransactionChecks
{
    internal static string? Refusal(
        XahauTransaction transaction, MarketState state, DexTrace trace, ICollection<MarketNeed> needs)
        => throw new NotImplementedException();
}
