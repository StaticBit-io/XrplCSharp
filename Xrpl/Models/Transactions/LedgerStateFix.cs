using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xrpl.Client.Exceptions;

namespace Xrpl.Models.Transactions
{
    /// <summary>
    /// The LedgerStateFix pseudo-transaction fixes ledger state inconsistencies.
    /// This is an administrative transaction.
    /// </summary>
    public interface ILedgerStateFix : ITransactionCommon
    {
        /// <summary>
        /// The type of ledger fix to apply.
        /// </summary>
        ushort? LedgerFixType { get; set; }

        /// <summary>
        /// The owner account whose ledger objects need fixing.
        /// </summary>
        string Owner { get; set; }
    }

    /// <inheritdoc cref="ILedgerStateFix" />
    public class LedgerStateFix : TransactionRequest, ILedgerStateFix
    {
        public LedgerStateFix()
        {
            TransactionType = TransactionType.LedgerStateFix;
        }

        /// <inheritdoc />
        [JsonPropertyName("LedgerFixType")]
        public ushort? LedgerFixType { get; set; }

        /// <inheritdoc />
        [JsonPropertyName("Owner")]
        public string Owner { get; set; }
    
        /// <summary>DirectoryLimit fix type: the book directory to fix.</summary>
        [JsonPropertyName("BookDirectory")]
        public string BookDirectory { get; set; }
}

    /// <inheritdoc cref="ILedgerStateFix" />
    public class LedgerStateFixResponse : TransactionResponse, ILedgerStateFix
    {
        /// <inheritdoc />
        [JsonPropertyName("LedgerFixType")]
        public ushort? LedgerFixType { get; set; }

        /// <inheritdoc />
        [JsonPropertyName("Owner")]
        public string Owner { get; set; }
    
        /// <summary>DirectoryLimit fix type: the book directory to fix.</summary>
        [JsonPropertyName("BookDirectory")]
        public string BookDirectory { get; set; }
}

    public partial class Validation
    {
        public static void ValidateLedgerStateFix(Dictionary<string, object> tx)
        {
            Common.ValidateBaseTransaction(tx);

            if (!tx.TryGetValue("LedgerFixType", out var fixType) || fixType is null)
                throw new ValidationException("LedgerStateFix: missing field LedgerFixType");

            // rippled 3.5.0 LedgerStateFix.cpp preflight. Type 2 is temDISABLED before fixCleanup3_2_0
            // but valid after it, so the stateless check accepts both known types.
            long fixTypeValue;
            try
            {
                fixTypeValue = System.Convert.ToInt64(fixType, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (System.Exception ex) when (ex is System.FormatException or System.InvalidCastException or System.OverflowException)
            {
                throw new ValidationException("LedgerStateFix: LedgerFixType must be a number");
            }

            string expectedField;
            string otherField;
            switch (fixTypeValue)
            {
                case 1:
                    expectedField = "Owner";
                    otherField = "BookDirectory";
                    break;
                case 2:
                    expectedField = "BookDirectory";
                    otherField = "Owner";
                    break;
                default:
                    // tefINVALID_LEDGER_FIX_TYPE
                    throw new ValidationException($"LedgerStateFix: invalid LedgerFixType {fixTypeValue}");
            }

            // Each fix type allows exactly one fix-specific field (temINVALID otherwise).
            if (!tx.TryGetValue(expectedField, out var expectedValue) || expectedValue is null)
                throw new ValidationException($"LedgerStateFix: missing field {expectedField} for LedgerFixType {fixTypeValue}");
            if (expectedValue is not string)
                throw new ValidationException($"LedgerStateFix: {expectedField} must be a string");
            if (tx.TryGetValue(otherField, out var otherValue) && otherValue is not null)
                throw new ValidationException($"LedgerStateFix: {otherField} must not be set for LedgerFixType {fixTypeValue}");

            // Gated on fixCleanup3_5_0 (temINVALID); a zero key matches no directory on any version.
            if (fixTypeValue == 2 && Common.IsZeroHash256(expectedValue))
                throw new ValidationException("LedgerStateFix: BookDirectory must not be zero");
        }
    }
}
