using System;
using System.Globalization;

using Xahau.Models.Transactions;

namespace Xahau.Client;

/// <summary>What became of a transaction that is in a validated ledger.</summary>
public enum SubmitOutcome
{
    /// <summary>It did what it says: <c>tesSUCCESS</c>.</summary>
    Succeeded,

    /// <summary>
    /// It did a part, and there is more to do: <c>tesPARTIAL</c>. Clearing a large namespace of hook state takes several
    /// transactions, for example. The fee is taken and the <c>Sequence</c> is used, so the next one is a new transaction with
    /// the next number: fill the original in again, sign and submit it, until the outcome is <see cref="Succeeded"/>.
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
public static class SubmitOutcomes
{
    // TER.h: 0 to 99 are successes, and from 100 on only the fee is taken.
    private const int FirstClaim = 100;

    /// <summary>
    /// The outcome of a transaction that was read from a node, by its hash or in a list; <c>null</c> as long as it is not in a
    /// validated ledger, and when its result is missing or is one that this library does not know.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    public static SubmitOutcome? GetOutcome(this XahauTransactionResponse transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Validated != false ? Of(transaction.Result) : null;
    }

    private static SubmitOutcome? Of(string? result) => result switch
    {
        null => null,
        "tesSUCCESS" => SubmitOutcome.Succeeded,
        "tesPARTIAL" => SubmitOutcome.Succeeded,
        _ when result.StartsWith("tec", StringComparison.Ordinal) => SubmitOutcome.Failed,
        // The node has no name for a code of a later release.
        _ when int.TryParse(result, NumberStyles.None, CultureInfo.InvariantCulture, out int code) && code >= FirstClaim =>
            SubmitOutcome.Failed,
        _ => SubmitOutcome.Succeeded,
    };
}
