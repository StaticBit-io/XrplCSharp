using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Creates or changes a trust line, which lets the sender hold a token.</summary>
public sealed class TrustSetResponse : XahauTransactionResponse
{
    /// <summary>The token and the most of it that the sender accepts to hold.</summary>
    public XahauAmount? LimitAmount { get; init; }

    /// <summary>How incoming balances of the line are valued, as billionths; 0 means face value.</summary>
    public uint? QualityIn { get; init; }

    /// <summary>How outgoing balances of the line are valued, as billionths; 0 means face value.</summary>
    public uint? QualityOut { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public TrustSetFlags? TypeFlags => (TrustSetFlags?)Flags;
}

/// <summary>The flags of a <c>TrustSet</c>.</summary>
[Flags]
public enum TrustSetFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Approve the other side to hold the sender's token. It cannot be taken back.</summary>
    tfSetfAuth = 0x00010000,

    /// <summary>Payments may not pass through the sender over this line.</summary>
    tfSetNoRipple = 0x00020000,

    /// <summary>Payments may pass through again.</summary>
    tfClearNoRipple = 0x00040000,

    /// <summary>Freeze the line.</summary>
    tfSetFreeze = 0x00100000,

    /// <summary>Lift the freeze.</summary>
    tfClearFreeze = 0x00200000,

    /// <summary>Freeze the line so that the holder cannot receive either.</summary>
    tfSetDeepFreeze = 0x00400000,

    /// <summary>Lift that freeze.</summary>
    tfClearDeepFreeze = 0x00800000,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
