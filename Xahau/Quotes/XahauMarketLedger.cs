using System;

namespace Xahau.Quotes;

/// <summary>A validated ledger that a market was loaded at.</summary>
public sealed record XahauMarketLedger
{
    internal XahauMarketLedger(uint index, string hash, DateTimeOffset closeTime)
    {
        Index = index;
        Hash = hash;
        CloseTime = closeTime;
    }

    /// <summary>Its index.</summary>
    public uint Index { get; }

    /// <summary>Its hash, 64 hex digits.</summary>
    public string Hash { get; }

    /// <summary>When it was closed.</summary>
    public DateTimeOffset CloseTime { get; }
}
