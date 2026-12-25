using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>The fields that autofill completes, with the values they have afterwards.</summary>
/// <param name="NetworkId">The network the transaction is for.</param>
/// <param name="Sequence">The number of the transaction, or 0 with a ticket.</param>
/// <param name="LastLedgerSequence">The last ledger that can take it.</param>
/// <param name="Fee">The fee, in drops of XAH.</param>
public sealed record XahauFilledFields(uint NetworkId, uint Sequence, uint LastLedgerSequence, XahauAmount Fee);
