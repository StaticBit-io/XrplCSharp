using System.Collections.Generic;
using System.Linq;

namespace Xahau.Quotes;

/// <summary>The amendments of the ledger that was loaded.</summary>
public sealed class XahauMarketRules
{
    internal XahauMarketRules(IEnumerable<XahauMarketAmendment> enabled, IEnumerable<XahauMarketAmendment> majorities)
    {
        Enabled = enabled.ToList().AsReadOnly();
        Majorities = majorities.ToList().AsReadOnly();
    }

    /// <summary>The amendments that are enabled.</summary>
    public IReadOnlyList<XahauMarketAmendment> Enabled { get; }

    /// <summary>Those that have a majority and will be enabled if they keep it.</summary>
    public IReadOnlyList<XahauMarketAmendment> Majorities { get; }
}
