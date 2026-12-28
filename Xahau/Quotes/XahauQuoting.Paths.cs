using System;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Transactions;

namespace Xahau.Quotes;

public static partial class XahauQuoting
{
    /// <summary>Stub.</summary>
    public static Task<XahauPathQuotes> QuotePathsAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();
}
