using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Utils;

namespace Xahau.Models.Common;

/// <summary>
/// One hook position of an account. The <c>Hook</c> object holds only what the position sets apart from the hook's
/// definition; <c>account_info</c> gives the values in effect, filled in from the definition.
/// </summary>
[InnerObject("Hook", Without = new[] { "CreateCode" }, Because = "SetHook puts the code into the HookDefinition only.")]
public sealed class InstalledHook
{
    /// <summary>The hash of the code; <c>null</c> on an empty position.</summary>
    public string? HookHash { get; init; }

    /// <summary>Which other hooks may change the state in the namespace of this hook on this account.</summary>
    [WrappedList("HookGrant")]
    public IReadOnlyList<HookGrant>? HookGrants { get; init; }

    /// <summary>The namespace of the state, 256 bits in hex.</summary>
    public string? HookNamespace { get; init; }

    /// <summary>
    /// In the <c>Hook</c> object, the parameters set for this account; in <c>account_info</c>, those in effect, the ones
    /// of the definition included.
    /// </summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <summary>
    /// The transaction types the hook runs on: the raw 256-bit mask in hex, bit 0 the lowest, one bit for each type
    /// number. A 0 bit means that it runs on the type, except for bit 22, <c>SetHook</c>, where a 1 bit means so.
    /// </summary>
    public string? HookOn { get; init; }

    /// <summary>The mask like <see cref="HookOn"/> for transactions that reach the account.</summary>
    public string? HookOnIncoming { get; init; }

    /// <summary>The mask like <see cref="HookOn"/> for transactions that the account sends.</summary>
    public string? HookOnOutgoing { get; init; }

    /// <summary>
    /// The transaction types the hook may emit, as a 256-bit mask in hex: a 0 bit means that it may emit the type, except
    /// for bit 22, <c>SetHook</c>, where a 1 bit means so.
    /// </summary>
    public string? HookCanEmit { get; init; }

    /// <summary>
    /// The version of the interface between hook and node. The <c>Hook</c> object does not have it; <c>account_info</c>
    /// takes it from the definition.
    /// </summary>
    public ushort? HookApiVersion { get; init; }

    /// <summary>The name of the hook, in hex. Not in use on mainnet yet.</summary>
    public string? HookName { get; init; }

    /// <summary>The flags of the installation, as set by <c>SetHook</c>.</summary>
    public uint? Flags { get; init; }

    /// <summary>Whether nothing is installed at this position: the object has no member.</summary>
    [JsonIgnore]
    public bool IsEmpty
        => HookHash is null && HookGrants is null && HookNamespace is null && HookParameters is null
            && HookOn is null && HookOnIncoming is null && HookOnOutgoing is null && HookCanEmit is null
            && HookApiVersion is null && HookName is null && Flags is null;
}

/// <summary>
/// A permission for hooks with one code to change the state of the hook that gives it, on any account or on one.
/// </summary>
public sealed class HookGrant
{
    /// <summary>The hash of the permitted code.</summary>
    public string? HookHash { get; init; }

    /// <summary>The only account on which that code is permitted; <c>null</c> for any.</summary>
    public string? Authorize { get; init; }

    /// <summary>Flags; none are defined.</summary>
    public uint? Flags { get; init; }
}

/// <summary>The flags of a remark.</summary>
[Flags]
public enum RemarkFlags : uint
{
    /// <summary>No flag: the remark can be changed.</summary>
    None = 0,

    /// <summary>The remark can never be changed or removed.</summary>
    Immutable = 1,
}

/// <summary>A named note on a ledger object, or in a <c>SetRemarks</c> a change of one.</summary>
public sealed class Remark
{
    /// <summary>The name, as hex of its bytes.</summary>
    public string? RemarkName { get; init; }

    /// <summary>The value, as hex of its bytes; <c>null</c> when a transaction removes the remark.</summary>
    public string? RemarkValue { get; init; }

    /// <summary>The flags as a number.</summary>
    public uint? Flags { get; init; }

    /// <summary><see cref="Flags"/> by name.</summary>
    [JsonIgnore]
    public RemarkFlags? EntryFlags => (RemarkFlags?)Flags;

    /// <summary><see cref="RemarkName"/> as text; <c>null</c> when it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? NameText => HexText.Decode(RemarkName);

    /// <summary><see cref="RemarkValue"/> as text; <c>null</c> when there is none or it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? ValueText => HexText.Decode(RemarkValue);

    /// <summary>A remark from texts, which are written in UTF-8, for a <c>SetRemarks</c>.</summary>
    /// <param name="name">The name, 1 to 256 bytes.</param>
    /// <param name="value">The value, 1 to 256 bytes, or <c>null</c> to remove the remark of this name.</param>
    /// <param name="isImmutable">
    /// Whether the remark can never be changed or removed again. A removal cannot have it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">A text has half of a surrogate pair.</exception>
    public static Remark FromText(string name, string? value, bool isImmutable = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new Remark
        {
            RemarkName = HexText.Encode(name),
            RemarkValue = value is null ? null : HexText.Encode(value),
            Flags = isImmutable ? (uint)RemarkFlags.Immutable : null,
        };
    }
}

/// <summary>One key of a signer list.</summary>
public sealed class SignerEntry
{
    /// <summary>The address of the signer.</summary>
    public string? Account { get; init; }

    /// <summary>How much its signature counts.</summary>
    public ushort? SignerWeight { get; init; }

    /// <summary>A 256-bit number in hex that the owner of the list may use as it likes.</summary>
    public string? WalletLocator { get; init; }
}

/// <summary>One price of an oracle.</summary>
public sealed class PriceData
{
    /// <summary>The currency code of the asset that is priced.</summary>
    public string? BaseAsset { get; init; }

    /// <summary>The currency code that the price is in.</summary>
    public string? QuoteAsset { get; init; }

    /// <summary>
    /// The price times ten to the power of <see cref="Scale"/>. <c>null</c> in an <c>OracleSet</c> removes the pair from
    /// the oracle; in the object it means that the last update gave no price for the pair.
    /// </summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? AssetPrice { get; init; }

    /// <summary>How many decimal places <see cref="AssetPrice"/> has; absent means 0. Not in an entry that removes its pair.</summary>
    public byte? Scale { get; init; }
}

/// <summary>A kind of credential, named by who issues it.</summary>
[InnerObject("Credential")]
public sealed class AcceptedCredential
{
    /// <summary>The account that issues the credential.</summary>
    public string? Issuer { get; init; }

    /// <summary>What the credential states, as bytes in hex.</summary>
    public string? CredentialType { get; init; }
}

/// <summary>An amendment with a majority.</summary>
public sealed class Majority
{
    /// <summary>The id of the amendment.</summary>
    public string? Amendment { get; init; }

    /// <summary>Since when it has the majority, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? CloseTime { get; init; }
}

/// <summary>A validator that is not counted.</summary>
public sealed class DisabledValidator
{
    /// <summary>Its master key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The ledger index from which it is not counted.</summary>
    public uint? FirstLedgerSequence { get; init; }
}

/// <summary>A validator that was active lately.</summary>
public sealed class ActiveValidator
{
    /// <summary>Its master key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The account of that key.</summary>
    public string? Account { get; init; }
}

/// <summary>A publisher of validator lists that imports trust.</summary>
public sealed class ImportVLKey
{
    /// <summary>Its key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The account of that key.</summary>
    public string? Account { get; init; }
}

/// <summary>What a validator committed to for the random numbers of a ledger.</summary>
public sealed class RandomDigestEntry
{
    /// <summary>The validator's key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The hash of the secret it will reveal next, in hex.</summary>
    public string? NextRandomDigest { get; init; }

    /// <summary>The ledger index of the commitment.</summary>
    public uint? LedgerSequence { get; init; }
}

/// <summary>The reward accounting of one side of a trust line.</summary>
[InnerObject("HighReward", "LowReward")]
public sealed class TrustLineReward
{
    /// <summary>The ledger index at which the reward period began.</summary>
    public uint? RewardLgrFirst { get; init; }

    /// <summary>The ledger index up to which the reward has been counted.</summary>
    public uint? RewardLgrLast { get; init; }

    /// <summary>When the period began, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? RewardTime { get; init; }

    /// <summary>The sum of the balance over ledgers since the last claim, as an amount of the token.</summary>
    public XahauAmount? TrustLineRewardAccumulator { get; init; }
}

/// <summary>A name and a value for a hook, both bytes in hex.</summary>
public sealed class HookParameter
{
    /// <summary>The name, up to 32 bytes.</summary>
    public string? HookParameterName { get; init; }

    /// <summary>
    /// The value, up to 256 bytes. <c>null</c> only in a <c>SetHook</c>, where it removes the parameter; a parameter of a
    /// transaction needs a value.
    /// </summary>
    public string? HookParameterValue { get; init; }
}
