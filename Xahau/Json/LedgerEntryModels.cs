using System;
using System.Collections.Generic;

using Xahau.Models.Ledger;

namespace Xahau.Json;

/// <summary>
/// The classes that ledger objects are read into. A class is added with one line here, and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// A class has the name of the type and <c>Entry</c>: it is a whole object and also the fields of one in metadata, so it
/// is no response. A property has the name of the field, except that an <c>ID</c> in it is written <c>Id</c>; the name of
/// the network then goes into <c>[JsonPropertyName]</c>.
/// </para>
/// <para>
/// <c>TestULedgerEntryModels</c> fails for a class that is missing here, for a type of the definitions that is neither
/// here nor of an amendment that is not enabled, and for a class whose members are not the fields of the table.
/// </para>
/// </remarks>
internal static class LedgerEntryModels
{
    internal static IReadOnlyDictionary<XahauLedgerEntryType, Type> All { get; } =
        new Dictionary<XahauLedgerEntryType, Type>
        {
            { XahauLedgerEntryType.Cron, typeof(CronEntry) },
            { XahauLedgerEntryType.Check, typeof(CheckEntry) },
            { XahauLedgerEntryType.HookDefinition, typeof(HookDefinitionEntry) },
            { XahauLedgerEntryType.EmittedTxn, typeof(EmittedTxnEntry) },
            { XahauLedgerEntryType.Hook, typeof(HookEntry) },
            { XahauLedgerEntryType.ImportVLSequence, typeof(ImportVLSequenceEntry) },
            { XahauLedgerEntryType.AppLoader, typeof(AppLoaderEntry) },
            { XahauLedgerEntryType.Manifest, typeof(ManifestEntry) },
            { XahauLedgerEntryType.NegativeUNL, typeof(NegativeUNLEntry) },
            { XahauLedgerEntryType.UNLReport, typeof(UNLReportEntry) },
            { XahauLedgerEntryType.SignerList, typeof(SignerListEntry) },
            { XahauLedgerEntryType.Ticket, typeof(TicketEntry) },
            { XahauLedgerEntryType.URIToken, typeof(URITokenEntry) },
            { XahauLedgerEntryType.AccountRoot, typeof(AccountRootEntry) },
            { XahauLedgerEntryType.DirectoryNode, typeof(DirectoryNodeEntry) },
            { XahauLedgerEntryType.Amendments, typeof(AmendmentsEntry) },
            { XahauLedgerEntryType.LedgerHashes, typeof(LedgerHashesEntry) },
            { XahauLedgerEntryType.Offer, typeof(OfferEntry) },
            { XahauLedgerEntryType.DepositPreauth, typeof(DepositPreauthEntry) },
            { XahauLedgerEntryType.RippleState, typeof(RippleStateEntry) },
            { XahauLedgerEntryType.FeeSettings, typeof(FeeSettingsEntry) },
            { XahauLedgerEntryType.Escrow, typeof(EscrowEntry) },
            { XahauLedgerEntryType.HookState, typeof(HookStateEntry) },
            { XahauLedgerEntryType.PayChannel, typeof(PayChannelEntry) },
            { XahauLedgerEntryType.Oracle, typeof(OracleEntry) },
            { XahauLedgerEntryType.Random, typeof(RandomEntry) },
        };
}
