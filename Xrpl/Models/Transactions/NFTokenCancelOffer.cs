using System.Linq;


// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/models/transactions/NFTokenCancelOffer.ts

using System.Collections.Generic;

using Xrpl.Client.Exceptions;

namespace Xrpl.Models.Transactions
{
    /// <inheritdoc cref="INFTokenCancelOffer" />
    public class NFTokenCancelOffer : TransactionRequest, INFTokenCancelOffer
    {
        public NFTokenCancelOffer()
        {
            TransactionType = TransactionType.NFTokenCancelOffer;
        }

        /// <inheritdoc />
        public string[] NFTokenOffers { get; set; }
    }
    /// <summary>
    /// The NFTokenCancelOffer transaction deletes existing NFTokenOffer objects.<br/>
    /// It is useful if you want to free up space on your account to lower your  reserve requirement.<br/>
    /// The transaction can be executed by the account that originally created  the NFTokenOffer, the account in the `Recipient` field of the NFTokenOffer  (if present), or any account if the NFTokenOffer has an `Expiration` and  the NFTokenOffer has already expired.
    /// </summary>
    public interface INFTokenCancelOffer : ITransactionCommon
    {
        /// <summary>
        /// An array of identifiers of NFTokenOffer objects that should be cancelled by this transaction.<br/>
        /// It is an error if an entry in this list points to an object that is not an NFTokenOffer object.<br/>
        /// It is not an error if an entry in this list points to an object that does not exist.<br/>
        /// This field is required.
        /// </summary>
        string[] NFTokenOffers { get; set; }
    }

    /// <inheritdoc cref="INFTokenCancelOffer" />
    public class NFTokenCancelOfferResponse : TransactionResponse, INFTokenCancelOffer
    {
        /// <inheritdoc />
        public string[] NFTokenOffers { get; set; }
    }

    public partial class Validation
    {
        /// <summary>
        /// Verify the form and type of an NFTokenCancelOffer at runtime.
        /// </summary>
        /// <param name="tx">An NFTokenCancelOffer Transaction.</param>
        /// <exception cref="ValidationException">When the NFTokenCancelOffer is Malformed.</exception>
        public static void ValidateNFTokenCancelOffer(Dictionary<string, object> tx)
        {
            Common.ValidateBaseTransaction(tx);
            if (!tx.TryGetValue("NFTokenOffers", out var NFTokenOffers) || NFTokenOffers is not List<object> { } offers)
                throw new ValidationException("NFTokenCancelOffer: missing field NFTokenOffers");

            if (offers.Count == 0)
                throw new ValidationException("NFTokenCancelOffer: empty field NFTokenOffers");

            // rippled 3.5.0 NFTokenCancelOffer.cpp preflight, gated on fixCleanup3_2_0: a zero offer id
            // cannot be passed as a ledger entry key.
            if (offers.Any(Common.IsZeroHash256))
                throw new ValidationException("NFTokenCancelOffer: NFTokenOffers must not contain a zero offer id");
        }

    }

}
