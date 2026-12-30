using System;
using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Made by the network: an amendment gained or lost its majority, or takes effect.</summary>
public sealed class EnableAmendmentResponse : XahauTransactionResponse
{
    /// <summary>The ledger that the change belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The id of the amendment, 256 bits in hex.</summary>
    public string? Amendment { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public EnableAmendmentFlags? TypeFlags => (EnableAmendmentFlags?)Flags;
}

/// <summary>What happened to the amendment; no flag means that it takes effect.</summary>
[Flags]
public enum EnableAmendmentFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>It gained a majority of the validators.</summary>
    tfGotMajority = 0x00010000,

    /// <summary>It lost that majority.</summary>
    tfLostMajority = 0x00020000,

    /// <summary>Only for tests of the node.</summary>
    tfTestSuite = 0x80000000,
}
