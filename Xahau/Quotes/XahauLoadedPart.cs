using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>
/// What the loaded part of a ledger gives, when not enough of it was loaded. It is <b>not</b> the result of the
/// transaction, which can be anything else.
/// </summary>
public sealed record XahauLoadedPart
{
    internal XahauLoadedPart(string engineResult, XahauAmount? spent, XahauAmount? received)
    {
        EngineResult = engineResult;
        Spent = spent;
        Received = received;
    }

    /// <summary>The code that the loaded part gives.</summary>
    public string EngineResult { get; }

    /// <summary>What would leave the sender on the loaded part; null when that code is not <c>tesSUCCESS</c>.</summary>
    public XahauAmount? Spent { get; }

    /// <summary>What would arrive on the loaded part; null when that code is not <c>tesSUCCESS</c>.</summary>
    public XahauAmount? Received { get; }
}
