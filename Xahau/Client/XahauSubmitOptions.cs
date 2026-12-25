using System;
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
///     (pending, stop) => File.WriteAllTextAsync(path, JsonSerializer.Serialize(pending), stop));
/// XahauTransactionOutcome outcome = await client.SubmitAndWait(payment, wallet, options);
/// // After a crash: await client.WaitForOutcome(JsonSerializer.Deserialize&lt;XahauPendingTransaction&gt;(text)!);
/// </code>
/// <para>The rest is set with <c>with</c>: <c>XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 5_000_000 }</c>.</para>
/// </remarks>
public sealed record XahauSubmitOptions
{
    private readonly uint? _lastLedgerDistance;

    private XahauSubmitOptions(Func<XahauPendingTransaction, CancellationToken, Task>? store) => Store = store;

    /// <summary>
    /// Nothing is recorded. For a transaction that does no harm when it is made twice, or whose signed bytes the caller has
    /// recorded already. If the process dies before the outcome is known, nobody can tell what became of the transaction.
    /// </summary>
    public static XahauSubmitOptions WithoutRecord { get; } = new(store: null);

    /// <summary>Gives the record of the transaction to the caller before the transaction is sent.</summary>
    /// <param name="store">
    /// Stores the record. It is called once, with the signed transaction that is going to be sent in
    /// <see cref="XahauPendingTransaction.Blob"/>, and nothing is sent before its task has ended. If it throws, nothing is sent and
    /// the caller gets its exception. If it takes so long that the last ledger of the transaction passes, the transaction is sent all
    /// the same, no ledger takes it, and it ends as expired. The token is that of the call.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
    public static XahauSubmitOptions RecordWith(Func<XahauPendingTransaction, CancellationToken, Task> store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new XahauSubmitOptions(store);
    }

    /// <summary>
    /// Whether the node drops the transaction unless it is a success at once (<c>fail_hard</c>). See the remarks of
    /// <see cref="XahauSubmit"/>: a refusal is no outcome then either.
    /// </summary>
    public bool FailHard { get; init; }

    /// <summary>
    /// The limit for the fee that is filled in, see <see cref="AutofillOptions.MaxFeeDrops"/>. A transaction that is signed already
    /// has its fee: with one, a limit is an <see cref="ArgumentException"/>.
    /// </summary>
    public ulong? MaxFeeDrops { get; init; }

    /// <summary>
    /// How many ledgers after the open one the transaction can still be applied, see
    /// <see cref="AutofillOptions.LastLedgerDistance"/>; <c>null</c> for the default of 20. With a transaction that is signed already it
    /// is an <see cref="ArgumentException"/>.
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
