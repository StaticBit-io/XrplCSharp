using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Xahau.Client;

/// <summary>How a transaction is submitted, and first of all what becomes of its record.</summary>
/// <remarks>
/// <para>
/// There is no default for the record. A program that dies between sending a transaction and learning its outcome can only find
/// out later with a <see cref="XahauPendingTransaction"/> that it has stored <b>before</b> anything was sent. So give the step that
/// stores it, or say with <see cref="WithoutRecord"/> that there is none:
/// </para>
/// <code>
/// XahauSubmitOptions options = XahauSubmitOptions.RecordWith(
///     (pending, stop) => File.WriteAllTextAsync($"{pending.Hash}.json", JsonSerializer.Serialize(pending), stop));
/// XahauTransactionOutcome outcome = await client.SubmitAndWait(payment, wallet, options);
/// // Now the outcome is certain, and the file can go. After a crash: await client.WaitForOutcome(JsonSerializer.Deserialize&lt;XahauPendingTransaction&gt;(text)!);
/// </code>
/// <para>The rest is set with <c>with</c>: <c>XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 5_000_000 }</c>.</para>
/// </remarks>
public sealed record XahauSubmitOptions
{
    private readonly uint? _lastLedgerDistance;

    private XahauSubmitOptions(Func<XahauPendingTransaction, CancellationToken, Task>? store) => Store = store;

    /// <summary>
    /// Nothing is recorded. For a transaction that does no harm when it is made twice, or whose record the caller has already. If the
    /// process dies before the outcome is known, nobody can tell what became of the transaction. The signed bytes alone are no
    /// record: submitting them again is safe, but they do not prove later that the transaction was <b>not</b> applied.
    /// </summary>
    public static XahauSubmitOptions WithoutRecord { get; } = new(store: null);

    /// <summary>Gives the record of the transaction to the caller before the transaction is sent.</summary>
    /// <param name="store">
    /// Stores the record. It is called once for each call that submits, with the signed transaction that is going to be sent in
    /// <see cref="XahauPendingTransaction.Blob"/>, and nothing is sent before its task has ended. If it throws, nothing is sent and
    /// the caller gets its exception. If it takes so long that the last ledger of the transaction passes, the transaction is sent all
    /// the same, no ledger takes it, and it ends as expired. The token is that of the call.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>The options can be used again</b>, and the step then gets another record. It must not overwrite one whose outcome is still
    /// open, so give each its own place, by its <see cref="XahauPendingTransaction.Hash"/> for example, or refuse the second.
    /// </para>
    /// <para>
    /// <b>A step that submits something itself</b> has to deal with the exceptions of that submission. A
    /// <see cref="XahauSubmittedException"/> that it lets through ends the call before it has submitted anything. The caller gets an
    /// <see cref="Xrpl.Client.Exceptions.XrplException"/> with that one inside, and the message names the transaction that the step
    /// submitted. <b>If the step submitted the very transaction of the record, that one may be applied.</b> Another transaction of the
    /// same account that is sent there takes the <c>Sequence</c> of this one.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="store"/> is made of several with <c>+=</c>. Only the task of the last one could be awaited, and the transaction
    /// would be sent while another still stores. Call them in one step, and await each.
    /// </exception>
    public static XahauSubmitOptions RecordWith(Func<XahauPendingTransaction, CancellationToken, Task> store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!store.HasSingleTarget)
        {
            throw new ArgumentException(
                "There are several steps in one delegate, and only the last of them would be awaited. Give one that awaits each.",
                nameof(store));
        }
        return new XahauSubmitOptions(store);
    }

    /// <summary>
    /// Whether the node drops the transaction unless it is a success at once (<c>fail_hard</c>). See the remarks of
    /// <see cref="XahauSubmit"/>: a refusal is no outcome then either.
    /// </summary>
    public bool FailHard { get; init; }

    /// <summary>
    /// The limit for the fee that is filled in, see <see cref="AutofillOptions.MaxFeeDrops"/>. A transaction that is signed already
    /// or has a <c>Fee</c> cannot be limited any more: then this is an <see cref="ArgumentException"/>.
    /// </summary>
    public ulong? MaxFeeDrops { get; init; }

    /// <summary>
    /// How many ledgers after the open one the transaction can still be applied, see
    /// <see cref="AutofillOptions.LastLedgerDistance"/>; <c>null</c> for the default of 20. With a transaction that is signed already or
    /// has a <c>LastLedgerSequence</c> it is an <see cref="ArgumentException"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It is not from 4 to 200.</exception>
    public uint? LastLedgerDistance
    {
        get => _lastLedgerDistance;
        init => _lastLedgerDistance = value is uint given ? AutofillOptions.CheckedDistance(given) : null;
    }

    internal Func<XahauPendingTransaction, CancellationToken, Task>? Store { get; }

    /// <summary>The part of the options that is about filling in.</summary>
    internal AutofillOptions Filling(AutofillOptions signature) => signature with
    {
        MaxFeeDrops = MaxFeeDrops,
        LastLedgerDistance = LastLedgerDistance ?? AutofillOptions.DefaultDistance,
    };

    /// <summary>The same for a transaction that brings the field, so that it is not filled in.</summary>
    internal void RequireEffect(JsonObject transaction, string parameter)
    {
        Require("Fee", nameof(MaxFeeDrops), MaxFeeDrops is not null);
        Require("LastLedgerSequence", nameof(LastLedgerDistance), LastLedgerDistance is not null);

        void Require(string field, string option, bool isSet)
        {
            if (isSet && transaction.ContainsKey(field))
            {
                throw new ArgumentException(
                    $"The transaction has a {field}, which is not filled in then, so {option} would do nothing. Leave one of them out.",
                    parameter);
            }
        }
    }

    /// <summary>A limit that would be passed over in silence is worse than none.</summary>
    internal void RequireNothingToFillIn(string parameter)
    {
        if (MaxFeeDrops is not null || LastLedgerDistance is not null)
        {
            throw new ArgumentException(
                $"The transaction is signed, so {nameof(MaxFeeDrops)} and {nameof(LastLedgerDistance)} cannot change it any more.",
                parameter);
        }
    }
}
