using System;
using System.Collections.Generic;

namespace Xahau.Models.Ledger;

/// <summary>
/// The ledger entry types of Xahau, with the numbers they have there.
/// </summary>
/// <remarks>
/// Every type of the definitions this library was made for is listed, also those whose amendment is not enabled.
/// </remarks>
public enum XahauLedgerEntryType
{
    /// <summary>A type that this version of the library does not know. The network has no such number.</summary>
    Unknown = -1,

    /// <summary><c>NFTokenOffer</c>.</summary>
    NFTokenOffer = 55,

    /// <summary><c>Cron</c>.</summary>
    Cron = 65,

    /// <summary><c>Check</c>.</summary>
    Check = 67,

    /// <summary><c>HookDefinition</c>.</summary>
    HookDefinition = 68,

    /// <summary><c>EmittedTxn</c>.</summary>
    EmittedTxn = 69,

    /// <summary><c>Hook</c>.</summary>
    Hook = 72,

    /// <summary><c>ImportVLSequence</c>.</summary>
    ImportVLSequence = 73,

    /// <summary><c>AppLoader</c>.</summary>
    AppLoader = 76,

    /// <summary><c>Manifest</c>.</summary>
    Manifest = 77,

    /// <summary><c>NegativeUNL</c>.</summary>
    NegativeUNL = 78,

    /// <summary><c>NFTokenPage</c>.</summary>
    NFTokenPage = 80,

    /// <summary><c>UNLReport</c>.</summary>
    UNLReport = 82,

    /// <summary><c>SignerList</c>.</summary>
    SignerList = 83,

    /// <summary><c>Ticket</c>.</summary>
    Ticket = 84,

    /// <summary><c>URIToken</c>.</summary>
    URIToken = 85,

    /// <summary><c>AccountRoot</c>.</summary>
    AccountRoot = 97,

    /// <summary><c>DirectoryNode</c>.</summary>
    DirectoryNode = 100,

    /// <summary><c>Amendments</c>.</summary>
    Amendments = 102,

    /// <summary><c>LedgerHashes</c>.</summary>
    LedgerHashes = 104,

    /// <summary><c>Bridge</c>.</summary>
    Bridge = 105,

    /// <summary><c>Offer</c>.</summary>
    Offer = 111,

    /// <summary><c>DepositPreauth</c>.</summary>
    DepositPreauth = 112,

    /// <summary><c>XChainOwnedClaimID</c>.</summary>
    XChainOwnedClaimID = 113,

    /// <summary><c>RippleState</c>.</summary>
    RippleState = 114,

    /// <summary><c>FeeSettings</c>.</summary>
    FeeSettings = 115,

    /// <summary><c>XChainOwnedCreateAccountClaimID</c>.</summary>
    XChainOwnedCreateAccountClaimID = 116,

    /// <summary><c>Escrow</c>.</summary>
    Escrow = 117,

    /// <summary><c>HookState</c>.</summary>
    HookState = 118,

    /// <summary><c>PayChannel</c>.</summary>
    PayChannel = 120,

    /// <summary><c>AMM</c>.</summary>
    AMM = 121,

    /// <summary><c>MPTokenIssuance</c>.</summary>
    MPTokenIssuance = 126,

    /// <summary><c>MPToken</c>.</summary>
    MPToken = 127,

    /// <summary><c>Oracle</c>.</summary>
    Oracle = 128,

    /// <summary><c>Credential</c>.</summary>
    Credential = 129,

    /// <summary><c>PermissionedDomain</c>.</summary>
    PermissionedDomain = 130,

    /// <summary><c>DID</c>.</summary>
    DID = 141,

    /// <summary><c>Random</c>.</summary>
    Random = 21102,
}

internal static class XahauLedgerEntryTypes
{
    private static readonly Dictionary<string, XahauLedgerEntryType> ByName = Names();

    /// <summary>
    /// The type with a name as the node writes it, or <see cref="XahauLedgerEntryType.Unknown"/>.
    /// <c>Enum.TryParse</c> would also take numbers, lists and spaces.
    /// </summary>
    internal static XahauLedgerEntryType Parse(string? name)
        => name is not null && ByName.TryGetValue(name, out XahauLedgerEntryType type) ? type : XahauLedgerEntryType.Unknown;

    private static Dictionary<string, XahauLedgerEntryType> Names()
    {
        Dictionary<string, XahauLedgerEntryType> names = new(StringComparer.Ordinal);
        foreach (XahauLedgerEntryType type in Enum.GetValues<XahauLedgerEntryType>())
            names[type.ToString()] = type;
        return names;
    }
}
