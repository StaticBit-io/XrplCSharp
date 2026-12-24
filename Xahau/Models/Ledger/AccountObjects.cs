using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>The flags of a signer list.</summary>
[Flags]
public enum SignerListFlags : uint
{
    /// <summary>No flag: an old list, which counts several times towards the reserve.</summary>
    None = 0,

    /// <summary>The list counts once towards the reserve.</summary>
    OneOwnerCount = 0x00010000,
}

/// <summary>The keys that can sign for an account together.</summary>
public sealed class SignerListEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public SignerListFlags? EntryFlags => (SignerListFlags?)Flags;

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The sum of weights that signatures have to reach.</summary>
    public uint? SignerQuorum { get; init; }

    /// <summary>The signers and their weights.</summary>
    [WrappedList("SignerEntry")]
    public IReadOnlyList<SignerEntry>? SignerEntries { get; init; }

    /// <summary>The number of the list; an account has one list, number 0.</summary>
    [JsonPropertyName("SignerListID")]
    public uint? SignerListId { get; init; }
}

/// <summary>A permission for one account to pay another that requires authorization.</summary>
public sealed class DepositPreauthEntry : XahauThreadedEntry
{
    /// <summary>The account that gave the permission.</summary>
    public string? Account { get; init; }

    /// <summary>The account that may pay it.</summary>
    public string? Authorize { get; init; }

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The kinds of credentials whose holders may pay it. Their amendment is not enabled yet.</summary>
    [WrappedList("Credential")]
    public IReadOnlyList<AcceptedCredential>? AuthorizeCredentials { get; init; }
}

/// <summary>A sequence number set aside for a later transaction.</summary>
public sealed class TicketEntry : XahauThreadedEntry
{
    /// <summary>The owner.</summary>
    public string? Account { get; init; }

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The sequence number set aside.</summary>
    public uint? TicketSequence { get; init; }
}

/// <summary>The start page of a web application of an account.</summary>
public sealed class AppLoaderEntry : XahauThreadedEntry
{
    /// <summary>The account.</summary>
    public string? Owner { get; init; }

    /// <summary>The document, as hex of its bytes.</summary>
    public string? AppLoader { get; init; }

    /// <summary>The number of the write, equal to <c>AppLoaderSequence</c> of the account.</summary>
    public uint? AppLoaderSequence { get; init; }
}
