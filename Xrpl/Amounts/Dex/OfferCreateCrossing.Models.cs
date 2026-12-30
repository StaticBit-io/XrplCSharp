using System;
using System.Globalization;

using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Utils;

namespace Xrpl.Amounts
{
    /// <summary>
    /// An <c>OfferCreate</c> crossed locally against a <see cref="DexSnapshot"/>, the way rippled
    /// 3.4.1's payment engine crosses it: every offer of the book in quality order, the AMM pool
    /// interleaved with them, the auto-bridge through XRP when neither side is XRP, and the
    /// result the node would return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The crossing repeats <c>OfferCreate</c>'s checks - the <c>tem</c> codes of
    /// <c>preflight</c>, the frozen, unfunded, expired and unauthorized cases of
    /// <c>preclaim</c>, the permissioned domain - then <c>OfferSequence</c>'s cancellation and
    /// <c>OfferCreate::flowCross</c> with the engine under it: strands, book steps, the AMM's
    /// synthetic offers and <c>StrandFlow</c>, including their rounding, so against the same
    /// state the amounts match the node's to the last digit.
    /// </para>
    /// <para>
    /// MPT books (<c>MPTokensV2</c>) cross as the node crosses them: the issuances' transfer fees,
    /// locks and trade permissions, the MPTokens a crossing creates, and an issuer's own offers
    /// bounded by what it may still issue. Not covered: sponsored reserves, and vault shares,
    /// whose underlying asset's permissions are not consulted. A result is exact only against the state
    /// it was given; <c>simulate</c> remains the reference for a transaction that is about to be
    /// submitted.
    /// </para>
    /// </remarks>
    public static partial class OfferCreateCrossing
    {
        /// <summary>
        /// What an <c>OfferCreate</c> by <paramref name="account"/> would do against
        /// <paramref name="snapshot"/>.
        /// </summary>
        /// <param name="snapshot">The ledger state to cross against.</param>
        /// <param name="account">The account placing the offer; it must be in the snapshot.</param>
        /// <param name="takerPays">The offer's <c>TakerPays</c>: what the account wants.</param>
        /// <param name="takerGets">The offer's <c>TakerGets</c>: what the account gives.</param>
        /// <param name="fee">The transaction's fee in drops, charged before anything is crossed.</param>
        /// <param name="flags">The offer's flags: <c>tfPassive</c>, <c>tfImmediateOrCancel</c>, <c>tfFillOrKill</c>, <c>tfSell</c>.</param>
        /// <param name="rules">The amendments in force; the current rules when null.</param>
        /// <exception cref="ArgumentException">The account is not in the snapshot, the two sides are the same asset, or the snapshot lists a trust line twice.</exception>
        public static OfferCrossingResult Cross(
            DexSnapshot snapshot,
            string account,
            XrplAmount takerPays,
            XrplAmount takerGets,
            ulong fee,
            OfferCreateFlags flags = 0,
            LedgerRules rules = null)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (account == null)
                throw new ArgumentNullException(nameof(account));
            if (XrplAmount.SameAsset(takerPays.Asset, takerGets.Asset))
                throw new ArgumentException("An offer cannot trade an asset for itself.");

            Order order = new Order
            {
                Account = account,
                TakerPays = takerPays,
                TakerGets = takerGets,
                Fee = fee,
                Flags = (OfferOrderFlags)(uint)flags,
            };

            // The same preflight as the transaction overload: without it an MPT side crossed while
            // MPTokensV2 is off, where the node answers temDISABLED.
            return Run(snapshot, order, rules);
        }

        /// <summary>What <paramref name="offer"/> would do against <paramref name="snapshot"/>.</summary>
        /// <remarks>
        /// With <c>OfferSequence</c>, the offer it cancels must be in the snapshot to be removed;
        /// <see cref="DexSnapshot.FromNodeAsync(Xrpl.Client.IXrplClient, OfferCreate, DexSnapshotOptions, System.Threading.CancellationToken)"/>
        /// reads it.
        /// </remarks>
        /// <param name="snapshot">The ledger state to cross against.</param>
        /// <param name="offer">The transaction, with its <c>Fee</c> set.</param>
        /// <param name="rules">The amendments in force; the current rules when null.</param>
        /// <exception cref="ArgumentException">The offer lacks its account or amounts, the account is not in the snapshot, or the snapshot lists a trust line twice.</exception>
        public static OfferCrossingResult Cross(DexSnapshot snapshot, OfferCreate offer, LedgerRules rules = null)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (offer?.Account == null || offer.TakerPays == null || offer.TakerGets == null)
                throw new ArgumentException("An offer needs Account, TakerPays and TakerGets.", nameof(offer));

            Order order = new Order
            {
                Account = offer.Account,
                TakerPays = offer.TakerPays.ToXrplAmount(),
                TakerGets = offer.TakerGets.ToXrplAmount(),
                Fee = offer.Fee?.Value is { } feeText ? ulong.Parse(feeText, CultureInfo.InvariantCulture) : 0,
                FeePayer = offer.GetFeePayer(),
                Flags = (OfferOrderFlags)(uint)(offer.Flags ?? 0),
                Sequence = offer.Sequence ?? 0,
                OfferSequence = offer.OfferSequence,
                TicketSequence = offer.TicketSequence,
                Expiration = offer.Expiration is { } expiration ? DateTimeUtils.ToRippleTime(expiration) : null,
                DomainId = offer.DomainID,
            };

            return Run(snapshot, order, rules);
        }
    }
}
