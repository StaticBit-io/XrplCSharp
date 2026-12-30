using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Made by the network: the validators changed the fees and reserves.</summary>
public sealed class SetFeeResponse : XahauTransactionResponse
{
    /// <summary>The ledger that the change belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The cost of a reference transaction in drops, in the older form.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? BaseFee { get; init; }

    /// <summary>The cost of a reference transaction in fee units, in the older form.</summary>
    public uint? ReferenceFeeUnits { get; init; }

    /// <summary>The reserve of an account in drops, in the older form.</summary>
    public uint? ReserveBase { get; init; }

    /// <summary>The reserve for each object an account owns in drops, in the older form.</summary>
    public uint? ReserveIncrement { get; init; }

    /// <summary>The cost of a reference transaction.</summary>
    public XahauAmount? BaseFeeDrops { get; init; }

    /// <summary>The reserve of an account.</summary>
    public XahauAmount? ReserveBaseDrops { get; init; }

    /// <summary>The reserve for each object an account owns.</summary>
    public XahauAmount? ReserveIncrementDrops { get; init; }
}
