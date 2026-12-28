#nullable disable
using System;

using Xahau.Models.Common;
using Xahau.Utils;

namespace Xrpl.Amounts
{
    internal readonly partial struct XrplAmount
    {
        /// <summary>
        /// Whether a token code, as 40 hex digits, is one that looks like XAH: <c>isBadCurrency</c> of the node
        /// (<c>UintTypes.h</c>). The token <c>XRP</c> is an ordinary one.
        /// </summary>
        internal static bool IsReservedCode(string currency) => LedgerText.IsBadCurrency(currency);

        internal static bool IsReservedCodeOfPayment(string currency) => LedgerText.IsBadCurrency(currency);
    }

    /// <summary>The ids the engine computes, with the functions of this library.</summary>
    internal static class DexIds
    {
        internal static string Offer(string account, uint sequence) => LedgerIds.Offer(account, sequence);

        internal static string Credential(string subject, string issuer, string typeHex) =>
            throw new NotSupportedException("Xahau has no credentials.");

        internal static string MptIssuer(string mptIssuanceId) => throw new NotSupportedException("Xahau has no MPTs.");
    }
}

namespace Xrpl.Sugar
{
    /// <summary>The engine was reached without the rules it is to follow: a fault of this library.</summary>
    /// <remarks>
    /// Derived from <see cref="Exception"/> alone. The engine catches <see cref="InvalidOperationException"/>,
    /// <see cref="OverflowException"/> and <see cref="DivideByZeroException"/>, as the node does, and makes a
    /// result of the transaction of them.
    /// </remarks>
    internal sealed class RulesNotGivenException : Exception
    {
        internal RulesNotGivenException()
            : base("The rules of the network have to be given.")
        {
        }
    }

    internal sealed partial class LedgerRules
    {
        /// <summary>
        /// Xahau has no rules to take for granted: the newest ones of <c>new LedgerRules()</c> are those
        /// of the XRP Ledger.
        /// </summary>
        internal static LedgerRules WhenNotGiven() => throw new RulesNotGivenException();
    }
}
