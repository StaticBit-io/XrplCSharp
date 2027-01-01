using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Xrpl.Amounts;
using Xrpl.Models;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Transactions;

// Contains Balance, IssuedCurrencyAmount

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/test/utils/getBalanceChanges.ts

namespace Xrpl.Utils;

/// <summary>
/// Utilities for computing balance changes (XRP, issued currencies and MPTs)
/// from transaction metadata's affected nodes.
/// </summary>
public static class BalanceChanges
{
    /// <summary>
    /// Internal representation of a single balance change for an account.
    /// </summary>
    private class BalanceChange
    {
        public string Account { get; set; } = string.Empty;

        public Currency Balance { get; set; } = null!;
    }

    /// <summary>
    /// Computes XRP balance change from a modified ledger node.
    /// </summary>
    private static BalanceChange GetXrpQuantity(NodeInfo node)
    {
        if (node.LedgerEntryType != LedgerEntryType.AccountRoot)
        {
            return null;
        }

        decimal? value = null;
        string account = null;
        var newField = node.NewFields is LOAccountRoot { } newNode ? newNode : null;
        var finalField = node.FinalFields is LOAccountRoot { } finalNode ? finalNode : null;
        var previousField = node.PreviousFields is LOAccountRoot { } previousNode ? previousNode : null;

        if (newField?.Balance is { } newBalance)
        {
            value = newBalance.ValueAsXrp;
            account = newField.Account;
        }
        else if (previousField?.Balance is { } previousBalance && finalField?.Balance is { } finalBalance)
        {
            value = finalBalance.ValueAsXrp - previousBalance.ValueAsXrp;
            account = finalField.Account;
        }

        if (value is not { } or 0)
        {
            return null;
        }

        return new BalanceChange
        {
            Account = account,
            Balance = new Currency()
            {
                ValueAsXrp = value,
            },
        };
    }

    /// <summary>
    /// Computes issued-currency (trustline) balance change from a modified node.
    /// Returns positive change for low limit issuer and negative for high limit issuer.
    /// </summary>
    private static List<BalanceChange> GetTrustlineQuantity(NodeInfo node)
    {
        if (node.LedgerEntryType != LedgerEntryType.RippleState)
        {
            return null;
        }

        XrplAmount? value = null;
        string account = null;
        string code = null;
        string issuer = null;
        var newField = node.NewFields is LORippleState { } newNode ? newNode : null;
        var finalField = node.FinalFields is LORippleState { } finalNode ? finalNode : null;
        var previousField = node.PreviousFields is LORippleState { } previousNode ? previousNode : null;

        if (newField?.Balance is { } newBalance)
        {
            value = newBalance.ToXrplAmount();
            account = newField.LowLimit.Issuer;
            code = newBalance.CurrencyCode;
            issuer = newField.HighLimit.Issuer;
        }
        else if (previousField?.Balance is { } previousBalance && finalField?.Balance is { } finalBalance)
        {
            // Exact, then rounded once to the ledger's sixteen digits, to nearest with ties to even.
            value = XrplAmountMath.ExactDifference(finalBalance.ToXrplAmount(), previousBalance.ToXrplAmount());
            account = finalField.LowLimit.Issuer;
            code = finalBalance.CurrencyCode;
            issuer = finalField.HighLimit.Issuer;
        }

        if (value is not { } delta || delta.IsZero)
        {
            return null;
        }

        // Create issued currency amount for difference
        var change = new Currency()
        {
            CurrencyCode = code,
            Issuer = issuer,
            Value = delta.ToString(),
        };

        return new List<BalanceChange>
        {
            // Low limit issuer receives positive delta
            new BalanceChange
            {
                Account = account,
                Balance = change,
            },

            // High limit issuer receives negative delta
            new BalanceChange
            {
                Account = issuer,
                Balance = new Currency
                {
                    CurrencyCode = code,
                    Issuer = account,
                    Value = (-delta).ToString(),
                },
            },
        };
    }

    /// <summary>
    /// One holder's <c>MPToken</c> node. <see cref="Delta"/> is null when the metadata does not say
    /// whether the amount changed; <see cref="FinalAmount"/> is then the amount the holder ends with.
    /// </summary>
    private sealed class MptHolderChange
    {
        public string Account { get; set; } = string.Empty;

        public string IssuanceId { get; set; } = string.Empty;

        public decimal? Delta { get; set; }

        public decimal FinalAmount { get; set; }
    }

    /// <summary>
    /// Computes MPT balance changes: each holder's <c>MPToken</c> amount, and the issuer's side as
    /// the opposite of the change in the issuance's <c>OutstandingAmount</c>, the way a trust line
    /// reports its issuer.
    /// </summary>
    /// <remarks>
    /// <c>MPTAmount</c> is a default field: a holder with nothing does not carry it, and rippled
    /// lists in <c>PreviousFields</c> only the fields the node had before. A modified <c>MPToken</c>
    /// that ends with an amount but lists no previous one therefore either went from zero to that
    /// amount or did not change it. The metadata settles which:
    /// <list type="bullet">
    /// <item><description>An issuance's <c>OutstandingAmount</c> is the sum of what its holders have
    /// in <c>MPTAmount</c>, what escrows lock (<c>LockedAmount</c>) and what is held confidentially
    /// (<c>ConfidentialOutstandingAmount</c>). So the holders' changes add up to the change of the
    /// first less the changes of the other two; without an issuance node none of them changed.
    /// When that leaves nothing for the unsettled holders, none of them changed; when it leaves
    /// all they end with, each of them came from zero. Anything in between is left out.</description></item>
    /// <item><description>Finishing an escrow does not change the sender's <c>MPTAmount</c>, only
    /// its <c>LockedAmount</c>.</description></item>
    /// </list>
    /// </remarks>
    private static List<BalanceChange> GetMptQuantities(List<(NodeInfo Node, bool Deleted)> nodes, List<LOEscrow> closedEscrows)
    {
        List<MptHolderChange> holders = new List<MptHolderChange>();
        Dictionary<string, (string Issuer, decimal Delta, decimal HoldersDelta)> issuances =
            new Dictionary<string, (string, decimal, decimal)>(StringComparer.Ordinal);

        foreach ((NodeInfo node, bool deleted) in nodes)
        {
            if (node.LedgerEntryType == LedgerEntryType.MPToken)
            {
                if (ReadMptHolder(node, deleted) is { } holder)
                    holders.Add(holder);
            }
            else if (node.LedgerEntryType == LedgerEntryType.MPTokenIssuance)
            {
                LOMPTokenIssuance created = node.NewFields as LOMPTokenIssuance;
                LOMPTokenIssuance final = node.FinalFields as LOMPTokenIssuance;
                LOMPTokenIssuance previous = node.PreviousFields as LOMPTokenIssuance;
                LOMPTokenIssuance state = created ?? final;
                if (state?.MPTokenIssuanceID is not { } id)
                    continue;

                // decimal before subtracting: OutstandingAmount is a ulong, and a decrease would wrap.
                decimal delta = created != null
                    ? created.OutstandingAmount ?? 0
                    : previous?.OutstandingAmount is { } before
                        ? (deleted ? 0m : (decimal)(final.OutstandingAmount ?? 0)) - before
                        : 0;
                decimal holdersDelta = delta
                    - ListedDelta(previous?.LockedAmount, final?.LockedAmount)
                    - ListedDelta(previous?.ConfidentialOutstandingAmount, final?.ConfidentialOutstandingAmount);
                issuances[id] = (state.Issuer, delta, holdersDelta);
            }
        }

        foreach (IGrouping<string, MptHolderChange> issuance in holders.GroupBy(h => h.IssuanceId, StringComparer.Ordinal))
        {
            foreach (LOEscrow escrow in closedEscrows.Where(e => e.Amount?.MPTokenIssuanceID == issuance.Key))
            {
                // Cancelling an escrow does not touch the destination's MPToken, so its node means a finish.
                if (escrow.Account == escrow.Destination || issuance.All(h => h.Account != escrow.Destination))
                    continue;

                foreach (MptHolderChange sender in issuance.Where(h => h.Account == escrow.Account && h.Delta == null))
                    sender.Delta = 0;
            }

            List<MptHolderChange> unknown = issuance.Where(h => h.Delta == null).ToList();
            if (unknown.Count == 0)
                continue;

            // No issuance node means a transfer between holders: the lookup then leaves zero.
            issuances.TryGetValue(issuance.Key, out (string Issuer, decimal Delta, decimal HoldersDelta) totals);
            decimal rest = totals.HoldersDelta - issuance.Where(h => h.Delta != null).Sum(h => h.Delta.Value);
            if (rest != 0 && rest != unknown.Sum(h => h.FinalAmount))
                continue;

            foreach (MptHolderChange holder in unknown)
                holder.Delta = rest == 0 ? 0 : holder.FinalAmount;
        }

        List<BalanceChange> changes = new List<BalanceChange>();
        foreach (MptHolderChange holder in holders)
        {
            if (holder.Delta is { } delta and not 0)
                changes.Add(new BalanceChange { Account = holder.Account, Balance = MptAmount(holder.IssuanceId, delta) });
        }

        foreach (KeyValuePair<string, (string Issuer, decimal Delta, decimal HoldersDelta)> issuance in issuances)
        {
            if (issuance.Value.Delta != 0 && !string.IsNullOrEmpty(issuance.Value.Issuer))
                changes.Add(new BalanceChange { Account = issuance.Value.Issuer, Balance = MptAmount(issuance.Key, -issuance.Value.Delta) });
        }

        return changes;
    }

    /// <summary>
    /// The change of an amount that <c>PreviousFields</c> lists. One that was zero before is not
    /// listed: it can only have grown, which takes from a holder and lists that holder's amount.
    /// </summary>
    private static decimal ListedDelta(ulong? previous, ulong? final) =>
        previous is { } before ? (decimal)(final ?? 0) - before : 0;

    private static MptHolderChange ReadMptHolder(NodeInfo node, bool deleted)
    {
        LOMPToken created = node.NewFields as LOMPToken;
        LOMPToken final = node.FinalFields as LOMPToken;
        LOMPToken previous = node.PreviousFields as LOMPToken;

        if (created != null)
        {
            return new MptHolderChange
            {
                Account = created.Account,
                IssuanceId = created.MPTokenIssuanceID,
                Delta = created.MPTAmount ?? 0,
                FinalAmount = created.MPTAmount ?? 0,
            };
        }

        if (final == null)
            return null;

        decimal finalAmount = deleted ? 0 : final.MPTAmount ?? 0;
        decimal? delta;
        if (previous?.MPTAmount is { } before)
            delta = finalAmount - before;
        else if (deleted)
            delta = -(decimal)(final.MPTAmount ?? 0);
        else
            delta = finalAmount == 0 ? 0 : null;

        return new MptHolderChange
        {
            Account = final.Account,
            IssuanceId = final.MPTokenIssuanceID,
            Delta = delta,
            FinalAmount = finalAmount,
        };
    }

    private static Currency MptAmount(string issuanceId, decimal value) => new Currency
    {
        MPTokenIssuanceID = issuanceId,
        Value = value.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Groups per-account balance changes and sums them.
    /// </summary>
    private static Dictionary<string, List<Currency>> GroupByAccount(IEnumerable<BalanceChange> changes)
    {
        return changes
            .GroupBy(node => node.Account)
            .ToDictionary(keySelector: c => c.Key, elementSelector: c => c.Select(v => v.Balance).ToList());
    }

    /// <summary>
    /// Computes balance changes per account from transaction metadata.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This walks every affected node and computes a delta for every account on the payment path,
    /// not only the one the caller has in mind, so the amounts it reads are untrusted: a payment
    /// can route through an offer in somebody's own token at any value the protocol allows.
    /// Issued-currency deltas are computed as <see cref="XrplAmount"/>, over the ledger's whole
    /// range: the difference is exact, then rounded once to sixteen significant digits, to nearest
    /// with ties to even, as rippled rounds. <see cref="Currency.Value"/> is written as rippled's
    /// <c>STAmount::getText</c> writes it: in scientific notation, a sixteen-digit mantissa and
    /// an exponent, when the exponent is above -5 or below -25 - from about 1e11 up and below
    /// about 1e-10, e.g. <c>1234567890120000e-4</c> for 123456789012. Read the value with
    /// <see cref="Currency.ToXrplAmount"/>, or with <see cref="Currency.ValueAsNumber"/> within
    /// the range of <see cref="decimal"/>, rather than as display text or with
    /// <see cref="System.Globalization.NumberStyles.Number"/>.
    /// </para>
    /// </remarks>
    /// <param name="metadata">Transaction metadata including affected nodes.</param>
    /// <returns>Dictionary mapping account addresses to balance changes (XRP string or IssuedCurrencyAmount).</returns>
    public static Dictionary<string, List<Currency>> GetBalanceChanges(ITransactionMetadata metadata)
    {
        var list = new List<BalanceChange>();
        var mptNodes = new List<(NodeInfo Node, bool Deleted)>();
        var closedEscrows = new List<LOEscrow>();

        foreach (var n in metadata.AffectedNodes)
        {
            var node = n.ModifiedNode != null
                ? new NodeInfo()
                {
                    LedgerEntryType = n.ModifiedNode.LedgerEntryType,
                    FinalFields = n.ModifiedNode.FinalFields,
                    PreviousFields = n.ModifiedNode.PreviousFields,
                    LedgerIndex = n.ModifiedNode.LedgerIndex,
                    PreviousTxnID = n.ModifiedNode.PreviousTxnID,
                    PreviousTxnLgrSeq = n.ModifiedNode.PreviousTxnLgrSeq,
                }
                : n.CreatedNode != null
                    ? new NodeInfo
                    {
                        LedgerEntryType = n.CreatedNode.LedgerEntryType,
                        NewFields = n.CreatedNode.NewFields,
                        LedgerIndex = n.CreatedNode.LedgerIndex,
                    }
                    : n.DeletedNode != null
                        ? new NodeInfo
                        {
                            LedgerEntryType = n.DeletedNode.LedgerEntryType,
                            LedgerIndex = n.DeletedNode.LedgerIndex,
                            FinalFields = n.DeletedNode.FinalFields,
                            PreviousFields = n.DeletedNode.PreviousFields,
                        }
                        : null;
            if (node == null)
            {
                continue;
            }

            if (node.LedgerEntryType == LedgerEntryType.AccountRoot)
            {
                if (GetXrpQuantity(node) is { } value)
                {
                    list.Add(value);
                }
            }
            else if (node.LedgerEntryType == LedgerEntryType.RippleState)
            {
                if (GetTrustlineQuantity(node) is { } values)
                {
                    list.AddRange(values);
                }
            }
            else if (node.LedgerEntryType is LedgerEntryType.MPToken or LedgerEntryType.MPTokenIssuance)
            {
                mptNodes.Add((node, n.DeletedNode != null));
            }
            else if (n.DeletedNode != null && node.FinalFields is LOEscrow escrow)
            {
                closedEscrows.Add(escrow);
            }
        }

        list.AddRange(GetMptQuantities(mptNodes, closedEscrows));

        return GroupByAccount(list);
    }
}