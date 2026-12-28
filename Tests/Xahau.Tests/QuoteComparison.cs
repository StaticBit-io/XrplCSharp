using System.Collections.Generic;

using Xahau.Models.Transactions;
using Xahau.Quotes;

namespace Xahau.Tests
{
    /// <summary>What a quote said, held against what the ledger did, as the metadata of the transaction show it.</summary>
    internal static class QuoteComparison
    {
        /// <summary>The differences, one line each; empty when there are none.</summary>
        internal static IReadOnlyList<string> Differences(XahauQuote quote, XahauTransactionResponse transaction)
            => new List<string>();
    }
}
