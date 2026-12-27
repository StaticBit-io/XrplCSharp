using System;
using System.Collections.Generic;
using System.Globalization;

using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xrpl.Amounts
{
    /// <summary>
    /// A <c>Payment</c> computed locally against a <see cref="DexSnapshot"/>, the way rippled
    /// 3.4.1 applies it: its paths turned into strands of trust lines, order books and AMM pools,
    /// run by the payment engine with <c>SendMax</c>, <c>DeliverMin</c>, partial payment and the
    /// limit quality, and the result the node would return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Repeated are <c>Payment</c>'s checks (the <c>tem</c> codes of <c>preflight</c>, the
    /// destination checks of <c>preclaim</c>, the credentials it presents, the permissioned
    /// domain, deposit authorization by account or by credentials), <c>RippleCalc</c> and
    /// <c>flow</c>: <c>toStrands</c> with its implied steps and loop checks, direct steps with
    /// their qualities, limits, NoRipple and transfer fees, book steps - the domain's books for
    /// a payment in a domain - and AMM pools, <c>StrandFlow</c>, and the trust lines a balance
    /// back at zero releases or deletes. A direct XRP payment is checked against the reserve.
    /// </para>
    /// <para>
    /// An MPT moves through <c>MPTEndpointStep</c>s and MPT books under <c>MPTokensV2</c>, and
    /// directly, with its transfer fee, before it. Not covered: sponsored reserves, and vault
    /// shares' underlying permissions. The paths come with the payment, as
    /// <c>ripple_path_find</c> returns them or <see cref="PathFinding"/> finds them. A result is
    /// exact only against the state it was given.
    /// </para>
    /// </remarks>
    public static partial class PaymentFlow
    {
        /// <summary>What <paramref name="payment"/> would do against <paramref name="snapshot"/>.</summary>
        /// <param name="snapshot">The ledger state; it must hold the sender, the accounts and lines on the paths, and the books they cross.</param>
        /// <param name="payment">The payment, with its <c>Fee</c> set.</param>
        /// <param name="rules">The amendments in force; the current rules when null.</param>
        /// <exception cref="ArgumentException">The sender is not in the snapshot, or the snapshot lists a trust line twice.</exception>
        public static PaymentFlowResult Evaluate(DexSnapshot snapshot, Payment payment, LedgerRules rules = null)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (payment == null)
                throw new ArgumentNullException(nameof(payment));
            if (payment.Amount == null || payment.Account == null || payment.Destination == null)
                throw new ArgumentException("A payment needs Account, Destination and Amount.", nameof(payment));

            XrplAmount amount = Read(payment.Amount);
            XrplAmount? sendMax = payment.SendMax == null ? null : Read(payment.SendMax);
            XrplAmount? deliverMin = payment.DeliverMin == null ? null : Read(payment.DeliverMin);
            PaymentFlags flags = payment.Flags ?? 0;
            PaymentOrder order = new PaymentOrder
            {
                Account = payment.Account,
                Destination = payment.Destination,
                DestinationTag = payment.DestinationTag,
                Amount = amount,
                SendMax = sendMax,
                DeliverMin = deliverMin,
                PartialPayment = flags.HasFlag(PaymentFlags.tfPartialPayment),
                LimitQuality = flags.HasFlag(PaymentFlags.tfLimitQuality),
                DefaultPaths = !flags.HasFlag(PaymentFlags.tfNoDirectRipple),
                Paths = Paths(payment.Paths),
                Fee = payment.Fee?.Value is { } feeText ? ulong.Parse(feeText, CultureInfo.InvariantCulture) : 0,
                FeePayer = payment.GetFeePayer(),
                Sequence = payment.Sequence,
                TicketSequence = payment.TicketSequence,
                DomainID = payment.DomainID,
                CredentialIDs = payment.CredentialIDs,
            };

            return Run(snapshot, order, rules);
        }

        private static XrplAmount Read(Currency amount) => amount.ToXrplAmount();

        /// <summary>The payment's paths as path elements; XRP is the currency "XRP" without an issuer.</summary>
        internal static List<IReadOnlyList<PathElement>> Paths(List<List<PathStep>> paths)
        {
            List<IReadOnlyList<PathElement>> result = new List<IReadOnlyList<PathElement>>();
            foreach (List<PathStep> path in paths ?? new List<List<PathStep>>())
            {
                List<PathElement> elements = new List<PathElement>();
                foreach (PathStep step in path ?? new List<PathStep>())
                    elements.Add(new PathElement(step.Account, step.CurrencyCode, step.Issuer, step.MPTokenIssuanceID));

                result.Add(elements);
            }

            return result;
        }
    }
    }
}
