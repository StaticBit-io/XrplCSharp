using System;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Utils;
using Xahau.Wallet;

namespace Xahau.Client;

/// <summary>What it takes to find out later what became of a submitted transaction.</summary>
/// <remarks>
/// Give it to <see cref="XahauSubmit.WaitForOutcome"/>. To survive a crash, store it before the transaction is sent: that is what
/// <see cref="XahauSubmitOptions.RecordWith"/> is for. <c>System.Text.Json</c> writes and reads it as it is.
/// </remarks>
/// <param name="Hash">The id of the transaction, calculated here from its bytes.</param>
/// <param name="NetworkId">The id of the network it was submitted to. A client of another one does not look for it.</param>
/// <param name="LastLedgerSequence">
/// The last ledger that can take it. <c>null</c> when the transaction has none: then there is no moment at which it is certain
/// that it was not applied.
/// </param>
/// <param name="LedgerBefore">
/// The index of a ledger that was validated before these bytes were submitted <b>for the first time</b>. The search begins
/// there. A later one can make a transaction that was applied look like one that was not.
/// </param>
/// <param name="LedgerBeforeHash">
/// The hash of that ledger. The ledgers that are read have to begin with it: it is what shows that they are of the same
/// chain. Without it, or with another one, a transaction that is not found stays unknown.
/// </param>
public sealed record XahauPendingTransaction(
    string Hash, uint NetworkId, uint? LastLedgerSequence, uint LedgerBefore, string? LedgerBeforeHash)
{
    /// <summary>
    /// The signed transaction in hex. As long as the outcome is not known, submitting these very bytes again is safe. Whoever has
    /// them can submit them, so <c>ToString</c> leaves them out. The wait does not need them; when they are there, the rest of the
    /// record is compared with them: <see cref="XahauSubmit.WaitForOutcome"/> refuses one that contradicts them, and takes from them
    /// what is missing.
    /// </summary>
    public string? Blob { get; init; }

    /// <summary>
    /// The account of the transaction. With <see cref="Sequence"/> or <see cref="TicketSequence"/> it serves a second look, after
    /// the last ledger: whether the number is used. Without them a transaction that is not found stays unknown.
    /// </summary>
    public string? Account { get; init; }

    /// <summary>The <c>Sequence</c> of the transaction; 0 with a ticket, and in a first import.</summary>
    public uint? Sequence { get; init; }

    /// <summary>The <c>TicketSequence</c> of the transaction, if it has one.</summary>
    public uint? TicketSequence { get; init; }

    /// <summary>
    /// Whether the same bytes may have been applied in <see cref="LedgerBefore"/> or an earlier ledger, from a submission before
    /// this one. Then a transaction that is not found stays unknown, because it may be in a
    /// ledger that was not looked at. Only a ticket that is still there after the last ledger proves the opposite, so with
    /// a ticket this is always <c>true</c>. With a <c>Sequence</c> the client sets it when the account had used the number.
    /// <b><c>null</c> counts as <c>true</c></b>: a store that has lost the member must not turn "unknown" into "never applied". The
    /// client always sets it.
    /// </summary>
    public bool? MayHaveBeenAppliedBefore { get; init; }

    /// <summary>
    /// Whether an answer has shown the transaction in a ledger, without a result that can be used. Then it is never reported as
    /// expired. A wait sets it in the record of its exception, so that the next one knows it.
    /// </summary>
    public bool WasSeen { get; init; }

    /// <summary>The ledger in which it was seen; <c>null</c> when it was not, or the answer did not say.</summary>
    public uint? SeenInLedger { get; init; }

    /// <summary>The record with everything in it that follows from <see cref="Blob"/>; the same one when there is none.</summary>
    /// <remarks>
    /// A record goes through a store, and a last ledger that is too early there would make a transaction that can still be applied
    /// look expired. The rules for signing are not applied: the transaction was submitted, and a later version must find it too.
    /// </remarks>
    /// <exception cref="ArgumentException">A member says something else than the bytes, or they cannot be read.</exception>
    internal XahauPendingTransaction CheckedWithBlob(string parameter)
    {
        if (Blob is null)
            return this;
        if (XahauBinary.DecodeTransaction(Blob, out string? error) is not JsonObject read || error is not null)
            throw new ArgumentException($"{nameof(Blob)} is not a whole transaction that can be read.", parameter);
        JsonObject transaction = TransactionInput.Copy(read);

        string account = transaction["Account"]!.GetValue<string>();
        uint? sequence = Number("Sequence");
        uint? ticket = Number("TicketSequence");
        uint? last = Number("LastLedgerSequence");
        Require(nameof(Hash), string.Equals(XahauBinary.TransactionHash(Blob), Hash, StringComparison.OrdinalIgnoreCase));
        Require(nameof(NetworkId), Number("NetworkID") == NetworkId);
        Require(nameof(Account), Account is null || Account == account);
        Require(nameof(Sequence), Sequence is null || Sequence == sequence);
        Require(nameof(TicketSequence), TicketSequence is null || TicketSequence == ticket);
        Require(nameof(LastLedgerSequence), LastLedgerSequence is null || LastLedgerSequence == last);
        return this with { Account = account, Sequence = sequence, TicketSequence = ticket, LastLedgerSequence = last };

        uint? Number(string name) => transaction[name] is JsonNode value ? (uint)value.GetValue<long>() : null;

        void Require(string member, bool isSame)
        {
            if (!isSame)
                throw new ArgumentException($"{member} is not that of the transaction in {nameof(Blob)}.", parameter);
        }
    }

    // For ToString: without Blob, because records end up in logs and whoever has the bytes can submit them.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(
            CultureInfo.InvariantCulture,
            $"{nameof(Hash)} = {Hash}, {nameof(NetworkId)} = {NetworkId}, {nameof(LastLedgerSequence)} = {LastLedgerSequence}, ");
        builder.Append(
            CultureInfo.InvariantCulture,
            $"{nameof(LedgerBefore)} = {LedgerBefore}, {nameof(LedgerBeforeHash)} = {LedgerBeforeHash}, {nameof(Account)} = {Account}, ");
        builder.Append(
            CultureInfo.InvariantCulture,
            $"{nameof(Sequence)} = {Sequence}, {nameof(TicketSequence)} = {TicketSequence}, ");
        builder.Append(
            CultureInfo.InvariantCulture,
            $"{nameof(MayHaveBeenAppliedBefore)} = {MayHaveBeenAppliedBefore}, {nameof(WasSeen)} = {WasSeen}, ");
        builder.Append(CultureInfo.InvariantCulture, $"{nameof(SeenInLedger)} = {SeenInLedger}");
        return true;
    }
}
