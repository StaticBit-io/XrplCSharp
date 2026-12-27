using System;

namespace Xahau.Quotes;

/// <summary>A validated ledger that a market was loaded at.</summary>
/// <param name="Index">Its index.</param>
/// <param name="Hash">Its hash, 64 hex digits.</param>
/// <param name="CloseTime">When it was closed.</param>
public sealed record XahauMarketLedger(uint Index, string Hash, DateTimeOffset CloseTime);
