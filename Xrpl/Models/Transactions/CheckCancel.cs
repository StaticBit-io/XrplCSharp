

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/models/transactions/checkCancel.ts

using System.Collections.Generic;

using Xrpl.Client.Exceptions;

namespace Xrpl.Models.Transactions
{
    /// <inheritdoc cref="ICheckCancel" />
    public class CheckCancel : TransactionRequest, ICheckCancel
    {
        public CheckCancel()
        {
            TransactionType = TransactionType.CheckCancel;
        }

        /// <inheritdoc />
        public string CheckID { get; set; }
    }

    /// <summary>
    /// Cancels an unredeemed Check, removing it from the ledger without sending any  money.<br/>
    /// The source or the destination of the check can cancel a Check at any  time using this transaction type.<br/>
    /// If the Check has expired, any address can  cancel it.
    /// </summary>
    public interface ICheckCancel : ITransactionCommon
    {
        /// <summary>
        /// The ID of the Check ledger object to cancel as a 64-character hexadecimal string.
        /// </summary>
        string CheckID { get; set; }
    }

    /// <inheritdoc cref="ICheckCancel" />
    public class CheckCancelResponse : TransactionResponse, ICheckCancel
    {
        /// <inheritdoc />
        public string CheckID { get; set; }    
    }

    public partial class Validation
    {
        /// <summary>
        /// Verify the form and type of a CheckCancel at runtime.
        /// </summary>
        /// <param name="tx"> A CheckCancel Transaction.</param>
        /// <exception cref="ValidationException">When the CheckCancel is malformed.</exception>
        public static void ValidateCheckCancel(Dictionary<string, object> tx)
        {
            Common.ValidateBaseTransaction(tx);
            if (tx.TryGetValue("CheckID", out var CheckID) && CheckID is not string {})
                throw new ValidationException("CheckCancel: invalid CheckID");
            // rippled 3.5.0 CheckCancel.cpp preflight, gated on fixCleanup3_3_0 (earlier nodes answer
            // tecNO_ENTRY: no check has a zero id, so the transaction can never succeed).
            if (Common.IsZeroHash256(CheckID))
                throw new ValidationException("CheckCancel: CheckID must not be zero");
        }
    }

}
