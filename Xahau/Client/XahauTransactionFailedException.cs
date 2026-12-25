using System;
using System.Collections.Generic;

using Xahau.Models.Metadata;
using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>A submitted transaction failed, and that is final.</summary>
/// <remarks>
/// <para>
/// <b>With <see cref="ReachedLedger"/></b> it is in a validated ledger with a <c>tec</c> result. The fee is taken and the
/// <c>Sequence</c> or ticket is used up; nothing else happened. Another attempt is a new transaction with the next number.
/// </para>
/// <para>
/// <b>Without it</b> the node refused the transaction, and it is in no ledger and cannot get into one: it is malformed in a way that
/// does not depend on the ledger, or it was filled in and signed in this very call and dropped because of <c>failHard</c>. No fee
/// was taken. Give the replacement <b>the same <c>Sequence</c></b> nevertheless: whatever happens, only one of the two can
/// then be applied.
/// </para>
/// <para>
/// A refusal that is not certainly final, as almost all are, is never reported with this exception: <c>SubmitAndWait</c> goes on
/// waiting. See <see cref="XahauSubmit"/>.
/// </para>
/// </remarks>
public sealed class XahauTransactionFailedException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="hash">The id of the transaction.</param>
    /// <param name="engineResult">The result code.</param>
    /// <param name="transaction">The transaction from the validated ledger; null when it did not get into one.</param>
    public XahauTransactionFailedException(
        string message, string hash, string engineResult, XahauTransactionResponse? transaction = null)
        : base(message)
    {
        Hash = hash;
        EngineResult = engineResult;
        Transaction = transaction;
    }

    /// <summary>The id of the transaction.</summary>
    public string Hash { get; }

    /// <summary>The result code, such as <c>tecHOOK_REJECTED</c> or <c>temBAD_AMOUNT</c>.</summary>
    public string EngineResult { get; }

    /// <summary>The transaction with its metadata; <c>null</c> without <see cref="ReachedLedger"/>.</summary>
    public XahauTransactionResponse? Transaction { get; }

    /// <summary>Whether it is in a validated ledger, so that the fee is taken and the <c>Sequence</c> used.</summary>
    public bool ReachedLedger => Transaction is not null;

    /// <summary>
    /// The hooks that ran, with their texts and codes: with <c>tecHOOK_REJECTED</c> they say who refused and why. Empty when none
    /// ran and without <see cref="ReachedLedger"/>. The texts are written by strangers.
    /// </summary>
    public IReadOnlyList<HookExecution> HookExecutions => Transaction?.Meta?.HookExecutions ?? Array.Empty<HookExecution>();
}
