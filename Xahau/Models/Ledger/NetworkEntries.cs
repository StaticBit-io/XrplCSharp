using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>The amendments of the network. There is one such object.</summary>
public sealed class AmendmentsEntry : XahauThreadedEntry
{
    /// <summary>The ids of the enabled amendments.</summary>
    public IReadOnlyList<string>? Amendments { get; init; }

    /// <summary>Amendments that have a majority and wait to be enabled.</summary>
    [WrappedList("Majority")]
    public IReadOnlyList<Majority>? Majorities { get; init; }
}

/// <summary>The fees and reserves of the network. There is one such object.</summary>
public sealed class FeeSettingsEntry : XahauThreadedEntry
{
    /// <summary>The old form of the base fee, in drops.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? BaseFee { get; init; }

    /// <summary>The old unit of the cost of a transaction.</summary>
    public uint? ReferenceFeeUnits { get; init; }

    /// <summary>The old form of the reserve of an account, in drops.</summary>
    public uint? ReserveBase { get; init; }

    /// <summary>The old form of the reserve of one object, in drops.</summary>
    public uint? ReserveIncrement { get; init; }

    /// <summary>The fee of the cheapest transaction, in drops of XAH.</summary>
    public XahauAmount? BaseFeeDrops { get; init; }

    /// <summary>The reserve of an account, in drops of XAH.</summary>
    public XahauAmount? ReserveBaseDrops { get; init; }

    /// <summary>The reserve of one object, in drops of XAH.</summary>
    public XahauAmount? ReserveIncrementDrops { get; init; }

    /// <summary>The ledger index at which the genesis of Xahau was activated.</summary>
    public uint? XahauActivationLgrSeq { get; init; }

    /// <summary>The number of accounts created so far, from which new ones take <c>AccountIndex</c>.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? AccountCount { get; init; }

    /// <summary>The id of the network, 21337 for mainnet.</summary>
    [JsonPropertyName("NetworkID")]
    public uint? NetworkId { get; init; }
}

/// <summary>Hashes of earlier ledgers, which every ledger keeps.</summary>
public sealed class LedgerHashesEntry : XahauLedgerEntry
{
    /// <summary>The first ledger index of the list. The node of this release does not write it.</summary>
    public uint? FirstLedgerSequence { get; init; }

    /// <summary>The last ledger index of the list.</summary>
    public uint? LastLedgerSequence { get; init; }

    /// <summary>The ledger hashes, oldest first.</summary>
    public IReadOnlyList<string>? Hashes { get; init; }
}

/// <summary>The validators that are taken out of the count for a while. There is one such object.</summary>
public sealed class NegativeUNLEntry : XahauThreadedEntry
{
    /// <summary>The validators taken out.</summary>
    [WrappedList("DisabledValidator")]
    public IReadOnlyList<DisabledValidator>? DisabledValidators { get; init; }

    /// <summary>The key of the validator to take out at the next flag ledger, in hex.</summary>
    public string? ValidatorToDisable { get; init; }

    /// <summary>The key of the validator to take back, in hex.</summary>
    public string? ValidatorToReEnable { get; init; }
}

/// <summary>The validators that were active lately. There is one such object.</summary>
public sealed class UNLReportEntry : XahauThreadedEntry
{
    /// <summary>The publisher keys whose validator lists are accepted for imports.</summary>
    [WrappedList("ImportVLKey")]
    public IReadOnlyList<ImportVLKey>? ImportVLKeys { get; init; }

    /// <summary>The validators that validated most of the last 256 ledgers.</summary>
    [WrappedList("ActiveValidator")]
    public IReadOnlyList<ActiveValidator>? ActiveValidators { get; init; }
}

/// <summary>The random numbers of the current ledger. There is one such object.</summary>
public sealed class RandomEntry : XahauThreadedEntry
{
    /// <summary>The ledger index the data is for.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>
    /// 256 bits in hex that the secrets of validators were mixed into and that every draw of a hook changes. Metadata
    /// does not have it.
    /// </summary>
    public string? RandomData { get; init; }

    /// <summary>How many validators' secrets went into the seed.</summary>
    public ushort? EntropyCount { get; init; }

    /// <summary>How many validators could have contributed.</summary>
    public ushort? EntropyDenominator { get; init; }

    /// <summary>The commitments of validators to their next secrets. Metadata does not have them.</summary>
    [WrappedList("RandomDigestEntry")]
    public IReadOnlyList<RandomDigestEntry>? RandomDigests { get; init; }
}

/// <summary>The newest validator list of a publisher that an import was proven with.</summary>
public sealed class ImportVLSequenceEntry : XahauThreadedEntry
{
    /// <summary>The publisher's key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The highest sequence number of its lists seen; older lists are refused.</summary>
    public uint? ImportSequence { get; init; }
}

/// <summary>The manifest of a validator or publisher key, which names the key it signs with.</summary>
public sealed class ManifestEntry : XahauThreadedEntry
{
    /// <summary>The account that published the manifest: that of the master key, on both copies.</summary>
    public string? Account { get; init; }

    /// <summary>The master key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The key in use, in hex; absent when the master key is revoked.</summary>
    public string? SigningPubKey { get; init; }

    /// <summary>The number of the manifest; a higher one replaces a lower one.</summary>
    public uint? Sequence { get; init; }

    /// <summary>The version of the format; absent means 0.</summary>
    public ushort? Version { get; init; }

    /// <summary>The domain of the operator, as hex of its text.</summary>
    public string? Domain { get; init; }

    /// <summary>The signature of the master key, in hex.</summary>
    public string? MasterSignature { get; init; }

    /// <summary>The signature of the key in use, in hex; absent when the master key is revoked.</summary>
    public string? Signature { get; init; }

    /// <summary>The id of the copy of this object under the other key.</summary>
    [JsonPropertyName("ManifestID")]
    public string? ManifestId { get; init; }

    /// <summary>The page of the manifest directory that lists it; only on the copy of the master key.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }
}

/// <summary>A transaction that the ledger runs for an account at set times.</summary>
public sealed class CronEntry : XahauThreadedEntry
{
    /// <summary>The account it runs for.</summary>
    public string? Owner { get; init; }

    /// <summary>The next run, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? StartTime { get; init; }

    /// <summary>
    /// <see cref="StartTime"/> as a time in UTC. The number 0, which means as soon as possible, reads as 2000-01-01T00:00:00Z.
    /// </summary>
    [JsonIgnore]
    public DateTimeOffset? StartTimeDate => LedgerTime.Read(StartTime);

    /// <summary>The seconds between runs.</summary>
    public uint? DelaySeconds { get; init; }

    /// <summary>How many runs follow the next one.</summary>
    public uint? RepeatCount { get; init; }

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }
}
