using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Quotes;

using Xrpl.Sugar;

namespace Xahau.Engine;

/// <summary>The amendments of a ledger as the engine takes them.</summary>
/// <remarks>The one place of this library in which rules of the engine are made.</remarks>
/// <param name="Rules">The rules of the files that Xrpl and Xahau share.</param>
/// <param name="GenesisSequence">
/// <c>XahauGenesis</c>: a new account starts at the close time of the parent ledger (<c>View.h:1273</c>).
/// </param>
/// <param name="LedgerSequenceForNewAccounts">
/// <c>DeletableAccounts</c>: without <see cref="GenesisSequence"/>, a new account starts at the ledger
/// (<c>View.h:1283</c>).
/// </param>
/// <param name="Accepted">
/// Ids of the enabled amendments that the library does not know, or that the pinned release does not support, and that the
/// caller accepted.
/// </param>
internal sealed record EngineRules(
    LedgerRules Rules, bool GenesisSequence, bool LedgerSequenceForNewAccounts, IReadOnlyList<string> Accepted)
{
    /// <summary>The rules of a ledger in which <paramref name="enabledIds"/> are enabled.</summary>
    /// <param name="enabledIds">The ids in the <c>Amendments</c> entry of the ledger.</param>
    /// <param name="acceptedIds">
    /// Ids of amendments, unknown or not supported by the pinned release, that the caller takes responsibility for.
    /// </param>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// With every amendment that stands in the way, not only the first.
    /// </exception>
    internal static EngineRules From(IReadOnlyCollection<string> enabledIds, IReadOnlyCollection<string> acceptedIds)
    {
        ArgumentNullException.ThrowIfNull(enabledIds);
        ArgumentNullException.ThrowIfNull(acceptedIds);

        HashSet<string> enabled = enabledIds.Select(id => id.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        HashSet<string> accepted = acceptedIds.Select(id => id.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        List<XahauMarketAmendment> inTheWay = new List<XahauMarketAmendment>();
        List<string> reasons = new List<string>();
        List<string> taken = new List<string>();

        bool canBeAccepted = false;
        foreach (string id in enabled.Order(StringComparer.Ordinal))
        {
            AmendmentEntry? entry = AmendmentClasses.Find(id);
            if (entry?.Class == AmendmentClass.Unsupported)
            {
                inTheWay.Add(new XahauMarketAmendment(entry.Id, entry.Name, false, null));
                reasons.Add($"{entry.Name} is enabled and not supported");
            }
            else if (entry is null || !entry.Supported)
            {
                if (accepted.Contains(id))
                {
                    taken.Add(id);
                    continue;
                }

                canBeAccepted = true;
                inTheWay.Add(new XahauMarketAmendment(id, entry?.Name, false, null));
                reasons.Add(entry is null
                    ? $"{id} is not known to this version of the library"
                    : $"{entry.Name} is enabled, and the release that the library was written for does not support it");
            }
        }

        // A retired amendment is in the code of the node whatever the ledger records.
        foreach (AmendmentEntry entry in AmendmentClasses.All)
        {
            if (entry.Class == AmendmentClass.AssumedOn && !entry.Retired && !enabled.Contains(entry.Id))
            {
                inTheWay.Add(new XahauMarketAmendment(entry.Id, entry.Name, true, null));
                reasons.Add($"{entry.Name} is not enabled, and the library only computes with it");
            }
        }

        if (inTheWay.Count > 0)
        {
            string advice = canBeAccepted
                ? " Update the library, or, to take responsibility for one that it does not know or that its release does "
                    + "not support, name its id in XahauMarketOptions.AcceptedAmendments."
                : " Update the library.";
            throw new XahauQuoteUnsupportedException(
                $"The library cannot quote under these amendments: {string.Join("; ", reasons)}.{advice}", inTheWay);
        }

        bool Enabled(string name) => IsOn(AmendmentClasses.Named(name), enabled);

        // Every property is named: a default of LedgerRules is a rule of the XRP Ledger. The node has none of the
        // amendments behind the ones that are false.
        LedgerRules rules = new LedgerRules
        {
            FixCleanup3_1_3 = false,
            FixCleanup3_2_0 = false,
            FixCleanup3_3_0 = false,
            FixCleanup3_4_0 = false,
            FixCleanup3_5_0 = false,
            FixCleanup3_5_0Known = false,
            LargeNumbers = false,
            FixAMMv1_1 = false,
            FixAMMv1_2 = false,
            FixAMMv1_3 = false,
            MPTokensV2 = false,
            LendingProtocolV1_1 = false,
            FixReducedOffersV2 = Enabled("fixReducedOffersV2"),
            FixFillOrKill = Enabled("fixFillOrKill"),
            AmountsBeforeNumber = !Enabled("fixUniversalNumber"),
            LockedBalances = Enabled("PaychanAndEscrowForTokens"),
            // The node keeps debits by layer whatever its arithmetic is.
            LayeredDebits = true,
        };

        return new EngineRules(rules, Enabled("XahauGenesis"), Enabled("DeletableAccounts"), taken);
    }

    /// <summary>The <c>Sequence</c> of an account that a transaction creates (<c>View.h:1270-1284</c>).</summary>
    /// <param name="parentCloseTime">When the ledger before that of the transaction closed.</param>
    /// <param name="ledgerSequence">The ledger of the transaction.</param>
    internal uint NewAccountSequence(uint parentCloseTime, uint ledgerSequence)
    {
        if (GenesisSequence)
            return parentCloseTime == 0 ? 1 : parentCloseTime;
        return LedgerSequenceForNewAccounts ? ledgerSequence : 1;
    }

    /// <summary>Whether the node behaves as with the amendment: a retired one it has in any ledger.</summary>
    internal static bool IsOn(AmendmentEntry entry, IReadOnlySet<string> enabled)
        => entry.Retired || enabled.Contains(entry.Id);
}
