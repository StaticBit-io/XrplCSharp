using System;
using System.Globalization;
using System.Text.RegularExpressions;

using Xahau.Models.Transactions;

namespace Xahau.Client;

/// <summary>What became of a transaction that is in a validated ledger.</summary>
public enum SubmitOutcome
{
    /// <summary>
    /// <c>tesSUCCESS</c>: the transaction was applied. <b>It does not say how much arrived</b>: a payment with
    /// <c>tfPartialPayment</c> succeeds also when it delivers a small part of its <c>Amount</c>. What arrived is
    /// <see cref="XahauTransactionResponse.DeliveredAmount"/>.
    /// </summary>
    Succeeded,

    /// <summary>
    /// <c>tesPARTIAL</c>: it did a part, and there is more to do. This is not a partial payment, which is
    /// <see cref="Succeeded"/>. A <c>SetHook</c> that clears a namespace of hook state with more than 256 entries ends so. The fee
    /// is taken and the <c>Sequence</c> is used. <b>Finish with <see cref="Hooks.HookOperation.ClearNamespace"/> of that
    /// namespace only</b>, in new transactions, until the outcome is <see cref="Succeeded"/>: do not send the original again, see
    /// <see cref="Hooks.HookOperation"/>.
    /// </summary>
    AppliedPartially,

    /// <summary>
    /// It did nothing but cost its fee and use its <c>Sequence</c>: a <c>tec</c> result, such as <c>tecHOOK_REJECTED</c>.
    /// <c>SubmitAndWait</c> throws <see cref="XahauTransactionFailedException"/> for it and never returns it.
    /// </summary>
    Failed,
}

/// <summary>A transaction in a validated ledger, which nothing changes any more.</summary>
/// <param name="Outcome"><see cref="SubmitOutcome.Succeeded"/> or <see cref="SubmitOutcome.AppliedPartially"/>.</param>
/// <param name="Transaction">The transaction with its metadata, hook executions included.</param>
public sealed record XahauTransactionOutcome(SubmitOutcome Outcome, XahauTransactionResponse Transaction);

/// <summary>Reads the outcome of a transaction.</summary>
public static partial class SubmitOutcomes
{
    // TER.h:267-284: 0 to 99 are successes, and from 100 to 255 only the fee is taken.
    private const int FirstClaim = 100;
    private const int LastClaim = 255;

    /// <summary>
    /// The outcome of a transaction that was read from a node, by its hash or in a list; <c>null</c> when the answer does not say
    /// both that the ledger is validated and which one it is, when that one is 0 or after the <c>LastLedgerSequence</c> of the
    /// transaction, which cannot be, and when the result is missing or is one that this library does not
    /// know. <c>null</c> is neither a success nor a failure. It is what <c>SubmitAndWait</c> decides by, too.
    /// </summary>
    /// <remarks>
    /// <b><see cref="SubmitOutcome.Succeeded"/> is not proof of payment in full.</b> Before you credit a payment, read
    /// <see cref="XahauTransactionResponse.DeliveredAmount"/>, never its <c>Amount</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    public static SubmitOutcome? GetOutcome(this XahauTransactionResponse transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.IsFromValidatedLedger() ? Of(transaction.Result) : null;
    }

    /// <summary>Whether an answer is good enough for an outcome that nothing changes any more.</summary>
    internal static bool IsFromValidatedLedger(this XahauTransactionResponse transaction)
        => transaction.Validated == true && transaction.LedgerIndex > 0
            && !(transaction.LedgerIndex > transaction.LastLedgerSequence);

    private static SubmitOutcome? Of(string? result) => result switch
    {
        null => null,
        "tesSUCCESS" => SubmitOutcome.Succeeded,
        "tesPARTIAL" => SubmitOutcome.AppliedPartially,
        // The name says enough, also when a later release added it.
        _ when ClaimName().IsMatch(result) => SubmitOutcome.Failed,
        // The node has no name for a code of a later release.
        _ when int.TryParse(result, NumberStyles.None, CultureInfo.InvariantCulture, out int code)
            && code is >= FirstClaim and <= LastClaim =>
            SubmitOutcome.Failed,
        _ => null,
    };

    [GeneratedRegex(@"\Atec[A-Z][A-Z0-9_]*\z")]
    private static partial Regex ClaimName();
}
