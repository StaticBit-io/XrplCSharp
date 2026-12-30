#nullable disable
using System;
using System.Collections.Generic;

using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xrpl.Amounts
{
#if XAHAU_ENGINE
    internal
#else
    public
#endif
    static partial class PaymentFlow
    {
        private const int MaxPathSize = 6;
        private const int MaxPathLength = 8;
        private const int MaxCredentials = 8;

        /// <summary>A <c>Payment</c>'s fields, as the engine reads them.</summary>
        internal sealed class PaymentOrder
        {
            internal string Account { get; init; }

            internal string Destination { get; init; }

            internal uint? DestinationTag { get; init; }

            internal XrplAmount Amount { get; init; }

            internal XrplAmount? SendMax { get; init; }

            internal XrplAmount? DeliverMin { get; init; }

            /// <summary><c>tfPartialPayment</c>.</summary>
            internal bool PartialPayment { get; init; }

            /// <summary><c>tfLimitQuality</c>.</summary>
            internal bool LimitQuality { get; init; }

            /// <summary>Whether the default path is taken: false under <c>tfNoDirectRipple</c>.</summary>
            internal bool DefaultPaths { get; init; } = true;

            /// <summary>The <c>Paths</c>; null or empty when the payment has none.</summary>
            internal List<IReadOnlyList<PathElement>> Paths { get; init; }

            internal ulong Fee { get; init; }

            /// <summary>The delegate or fee sponsor who pays the fee; null for the account.</summary>
            internal string FeePayer { get; init; }

            internal uint? Sequence { get; init; }

            internal uint? TicketSequence { get; init; }

            internal string DomainID { get; init; }

            /// <summary>The <c>CredentialIDs</c>; null when the payment has none, which is not the same as an empty list.</summary>
            internal List<string> CredentialIDs { get; init; }
        }

        /// <summary>
        /// A <c>Payment</c> given as plain values: what <c>Payment::preflight</c> and on do with
        /// it, the same as for the transaction.
        /// </summary>
        internal static PaymentFlowResult Run(DexSnapshot snapshot, PaymentOrder payment, LedgerRules rules, DexTrace trace = null)
        {
            rules ??= LedgerRules.WhenNotGiven();
            trace?.Preclaimed(refused: false);
            string account = payment.Account;
            string destination = payment.Destination;
            XrplAmount amount = payment.Amount;
            XrplAmount? sendMax = payment.SendMax;
            XrplAmount? deliverMin = payment.DeliverMin;
            bool partialPayment = payment.PartialPayment;
            bool limitQuality = payment.LimitQuality;
            bool defaultPaths = payment.DefaultPaths;
            List<IReadOnlyList<PathElement>> paths = payment.Paths ?? new List<IReadOnlyList<PathElement>>();
            bool hasPaths = paths.Count > 0;
            ulong fee = payment.Fee;

            // getMaxSourceAmount: SendMax, or the amount - an issued currency as the sender's own issue.
            XrplAmount maxSource = sendMax ?? (amount.Kind != AmountKind.Iou
                ? amount
                : amount.WithAsset(new IssuedCurrency { Currency = amount.Asset.Currency, Issuer = account }));

            if (Preflight(account, destination, amount, sendMax, maxSource, deliverMin, paths, partialPayment, limitQuality, defaultPaths, rules) is { } malformed)
                return NotApplied(snapshot, malformed, trace);
            if (PreflightExtras(payment, rules) is { } malformedExtras)
                return NotApplied(snapshot, malformedExtras, trace);

            DexWorld world = new DexWorld(snapshot, account, fee, payment.FeePayer)
            {
                RecordPasses = true,
                Sequence = payment.Sequence,
                TicketSequence = payment.TicketSequence,
                Trace = trace,
            };

            // Up to the domain check is Payment::preclaim: what it refuses, it refuses on the untouched state.
            if (trace != null)
                trace.Stage = DexStage.Preclaim;

            if (!world.Accounts.ContainsKey(account))
                throw new ArgumentException("The sender is not in the snapshot.", nameof(payment));

            bool destinationExists = world.Accounts.TryGetValue(destination, out DexAccount destinationAccount);
            if (!destinationExists)
            {
                if (amount.Kind != AmountKind.Xrp)
                    return Preclaimed(world, rules, "tecNO_DST");
                if (partialPayment)
                    return Preclaimed(world, rules, "telNO_DST_PARTIAL");
                if (amount.StMantissa < snapshot.ReserveBase)
                    return Preclaimed(world, rules, "tecNO_DST_INSUF_XRP");
            }
            else if (destinationAccount.RequireDestinationTag && payment.DestinationTag == null)
            {
                return Preclaimed(world, rules, "tecDST_TAG_NEEDED");
            }

            bool transitive = hasPaths || sendMax != null || amount.Kind != AmountKind.Xrp;
            if (transitive && (paths.Count > MaxPathSize || paths.Exists(p => p.Count > MaxPathLength)))
                return Preclaimed(world, rules, "telBAD_PATH_COUNT");

            // Before MPTokensV2 an MPT moves straight from the sender to the destination, not through the engine.
            bool ripple = transitive && (amount.Kind != AmountKind.Mpt || rules.MPTokensV2);

            if (CheckCredentials(world, payment.CredentialIDs, account) is { } badCredentials)
                return Preclaimed(world, rules, badCredentials);
            if (CheckDomain(world, payment.DomainID, account, destination, rules) is { } notInDomain)
                return Preclaimed(world, rules, notInDomain);

            if (trace != null)
                trace.Stage = DexStage.Apply;

            // doApply: a member whose only matching credentials have expired is refused now.
            if (!string.IsNullOrEmpty(payment.DomainID) && rules.FixCleanup3_4_0 &&
                (VerifyDomain(world, payment.DomainID, account) ?? VerifyDomain(world, payment.DomainID, destination)) is { } expired)
            {
                // The deletion of the expired credentials stays with tecEXPIRED.
                return Applied(world, expired == "tecEXPIRED" ? WithoutExpiredCredentials(world, payment, rules) : new DexView(world, rules), expired, null, null);
            }

            // The destination account is created before any funds move.
            if (!destinationExists)
                world.Accounts.Create(destinationAccount = new DexAccount { Address = destination });

            DexView view = WithoutExpiredCredentials(world, payment, rules);
            if (ripple)
                return Ripple(world, view, payment, account, destination, destinationAccount, amount, maxSource, deliverMin, paths, partialPayment, limitQuality, defaultPaths, rules);

            return amount.Kind == AmountKind.Mpt
                ? DirectMpt(world, view, payment, account, destination, destinationAccount, amount, maxSource, deliverMin, partialPayment)
                : DirectXrp(world, view, payment, account, destination, destinationAccount, amount, fee, world.FeePayer);
        }

        /// <summary>A code of <c>preclaim</c>: a <c>tec</c> one charges the fee, any other leaves no trace on the ledger.</summary>
        private static PaymentFlowResult Preclaimed(DexWorld world, LedgerRules rules, string result)
        {
            world.Trace?.Preclaimed(refused: true);
            return result.StartsWith("tec", StringComparison.Ordinal)
                ? Applied(world, new DexView(world, rules), result, null, null)
                : NotApplied(world.Snapshot, result, world.Trace);
        }

        /// <summary>
        /// A payment <c>verifyDepositPreauth</c> refuses. Under <c>tecEXPIRED</c> the node deletes,
        /// after the reset, every credential deleted until then: those of the domain, already gone in
        /// <paramref name="view"/>, and the expired ones the payment presents.
        /// </summary>
        private static PaymentFlowResult Refused(DexWorld world, DexView view, List<string> credentialIds, string result)
        {
            if (result != "tecEXPIRED")
                return Applied(world, new DexView(world, view.Rules), result, null, null);

            view.RemovePresentedCredentials(credentialIds);
            return Applied(world, view, result, null, null);
        }

        /// <summary>A view of the ledger once <c>doApply</c> has deleted the expired credentials of a domain payment's two parties.</summary>
        private static DexView WithoutExpiredCredentials(DexWorld world, PaymentOrder payment, LedgerRules rules)
        {
            DexView view = new DexView(world, rules);
            if (!string.IsNullOrEmpty(payment.DomainID))
            {
                view.RemoveExpiredCredentials(payment.DomainID, payment.Account);
                view.RemoveExpiredCredentials(payment.DomainID, payment.Destination);
            }

            return view;
        }

        /// <summary>
        /// A direct MPT payment as <c>Payment::doApply</c> makes it before <c>MPTokensV2</c>: both
        /// accounts authorized, the MPT transferable, unlocked between holders, and the issuance's
        /// transfer fee charged on top of the amount between holders.
        /// </summary>
        private static PaymentFlowResult DirectMpt(
            DexWorld world,
            DexView view,
            PaymentOrder payment,
            string account,
            string destination,
            DexAccount destinationAccount,
            XrplAmount amount,
            XrplAmount maxSource,
            XrplAmount? deliverMin,
            bool partialPayment)
        {
            LedgerRules rules = view.Rules;
            IssuedCurrency mpt = amount.Asset;
            string refused = view.RequireMptAuth(account, mpt, MptAuth.Strong) ??
                             view.RequireMptAuth(destination, mpt, MptAuth.Strong) ??
                             view.CanTransfer(mpt, account, destination) ??
                             VerifyDepositPreauth(world, payment.CredentialIDs, account, destination, destinationAccount);
            if (refused != null)
                return Refused(world, view, payment.CredentialIDs, refused);

            string issuer = DexAssets.MptIssuer(mpt.MptIssuanceId);
            uint rate = OfferCrossing.QualityOne;
            bool betweenHolders = !string.Equals(account, issuer, StringComparison.Ordinal) && !string.Equals(destination, issuer, StringComparison.Ordinal);
            if (betweenHolders)
            {
                // Locked, an MPT moves only to or from its issuer.
                if (view.IsFrozen(account, mpt) || view.IsFrozen(destination, mpt))
                    return Applied(world, new DexView(world, rules), "tecLOCKED", null, null);

                rate = world.MptTransferRate(mpt);
            }

            XrplAmount deliver = amount;
            bool exceedsSendMax;
            if (rules.FixCleanup3_5_0)
            {
                // Exact integer arithmetic: the legacy multiply and divide overflow on large MPT
                // amounts and can charge more than SendMax. The cost rounds up, as the fee
                // accountSend charges; a cost that overflows exceeds any SendMax.
                XrplAmount? required = TryMulRatio(amount, rate, OfferCrossing.QualityOne, roundUp: true, rules);
                exceedsSendMax = required is not { } cost || maxSource < cost;
                if (partialPayment && exceedsSendMax)
                {
                    // Rounded down, so the sender is never charged more than SendMax.
                    deliver = OfferCrossing.MulRatio(maxSource, OfferCrossing.QualityOne, rate, roundUp: false, rules);
                    if (deliver <= XrplAmount.Zero(mpt))
                        return Applied(world, new DexView(world, rules), "tecPATH_PARTIAL", null, null);

                    exceedsSendMax = false;
                }
            }
            else
            {
                XrplAmount required = XrplAmountMath.Multiply(amount, StepMath.RateAmount(rate), mpt, rules);
                if (partialPayment && required > maxSource)
                {
                    required = maxSource;
                    deliver = XrplAmountMath.Divide(maxSource, StepMath.RateAmount(rate), mpt, rules);
                }

                exceedsSendMax = required > maxSource;
            }

            if (exceedsSendMax || (deliverMin is { } min && deliver < min))
                return Applied(world, new DexView(world, rules), "tecPATH_PARTIAL", null, null);

            // accountSend: direct to or from the issuer, through it between holders with the fee.
            string sent;
            XrplAmount paid = deliver;
            if (!betweenHolders)
            {
                sent = string.Equals(account, issuer, StringComparison.Ordinal) && IssueOverflows(view, mpt, deliver)
                    ? "tecPATH_DRY"
                    : view.SendMpt(account, destination, deliver);
            }
            else
            {
                paid = TransitCost(deliver, rate, rules);
                sent = view.SendMpt(issuer, destination, deliver) ?? view.SendMpt(account, issuer, paid);
            }

            if (sent is "tecINSUFFICIENT_FUNDS" or "tecPATH_DRY")
                sent = "tecPATH_PARTIAL";
            if (sent != null)
                return Applied(world, new DexView(world, rules), sent, null, null);

            return Applied(world, view, "tesSUCCESS", deliver, paid);
        }

        /// <summary>
        /// What <c>accountSend</c> takes from a holder sending an MPT through its issuer: the amount
        /// with the transfer fee, exact and rounded up under <c>fixCleanup3_5_0</c>
        /// (<c>addTransferFee</c>), through <c>multiply</c> before it.
        /// </summary>
        internal static XrplAmount TransitCost(XrplAmount amount, uint rate, LedgerRules rules)
        {
            if (!rules.FixCleanup3_5_0)
                return XrplAmountMath.Multiply(amount, StepMath.RateAmount(rate), amount.Asset, rules);

            return rate == OfferCrossing.QualityOne
                ? amount
                : OfferCrossing.MulRatio(amount, rate, OfferCrossing.QualityOne, roundUp: true, rules);
        }

        /// <summary><c>tryMulRatio</c>: <see cref="OfferCrossing.MulRatio"/>, or null when the result overflows.</summary>
        private static XrplAmount? TryMulRatio(XrplAmount amount, uint num, uint den, bool roundUp, LedgerRules rules)
        {
            try
            {
                return OfferCrossing.MulRatio(amount, num, den, roundUp, rules);
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        /// <summary><c>isMPTOverflow</c> without overflow allowed: issuing would take OutstandingAmount past MaximumAmount.</summary>
        private static bool IssueOverflows(DexView view, IssuedCurrency mpt, XrplAmount amount)
        {
            DexMptIssuance issuance = view.World.Issuance(mpt);
            long maximum = view.MaxMptAmount(mpt);
            long send = checked((long)amount.StMantissa);
            return issuance == null || send > maximum || (long)issuance.OutstandingAmount > maximum - send;
        }

        /// <summary>The credential and domain fields' own malformations (<c>credentials::checkFields</c>).</summary>
        private static string PreflightExtras(PaymentOrder payment, LedgerRules rules)
        {
            if (rules.FixCleanup3_2_0 && payment.DomainID != null && payment.DomainID.Trim('0').Length == 0)
                return "temMALFORMED";

            if (payment.CredentialIDs == null)
                return null;
            if (payment.CredentialIDs.Count == 0 || payment.CredentialIDs.Count > MaxCredentials)
                return "temMALFORMED";

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in payment.CredentialIDs)
            {
                if (rules.FixCleanup3_4_0 && (id == null || id.Trim('0').Length == 0))
                    return "temMALFORMED";
                if (!seen.Add(id ?? string.Empty))
                    return "temMALFORMED";
            }

            return null;
        }

        /// <summary><c>credentials::valid</c>: each credential presented exists, is the sender's, and was accepted.</summary>
        private static string CheckCredentials(DexWorld world, List<string> credentialIds, string account)
        {
            foreach (string id in credentialIds ?? new List<string>())
            {
                if (!world.CredentialsById.TryGetValue(id, out DexCredential credential) ||
                    !string.Equals(credential.Subject, account, StringComparison.Ordinal) ||
                    !credential.Accepted)
                {
                    return "tecBAD_CREDENTIALS";
                }
            }

            return null;
        }

        /// <summary><c>Payment::preclaim</c>'s domain check: the sender and the destination are both members.</summary>
        private static string CheckDomain(DexWorld world, string domainId, string account, string destination, LedgerRules rules)
        {
            if (string.IsNullOrEmpty(domainId))
                return null;

            foreach (string member in new[] { account, destination })
            {
                if (rules.FixCleanup3_4_0)
                {
                    // Expired credentials pass here; doApply refuses them.
                    string valid = world.ValidDomain(domainId, member);
                    if (valid == "tecOBJECT_NOT_FOUND" || (valid != null && valid != "tecEXPIRED"))
                        return "tecNO_PERMISSION";
                }
                else if (!world.AccountInDomain(member, domainId))
                {
                    return "tecNO_PERMISSION";
                }
            }

            return null;
        }

        /// <summary><c>verifyValidDomain</c>: null for a member, <c>tecEXPIRED</c> when its matching credentials have expired.</summary>
        private static string VerifyDomain(DexWorld world, string domainId, string member) =>
            world.ValidDomain(domainId, member) switch
            {
                null => null,
                "tecEXPIRED" => "tecEXPIRED",
                _ => "tecNO_PERMISSION",
            };

        /// <summary><c>Payment::preflight</c>: the malformed payments, refused before any fee.</summary>
        private static string Preflight(
            string account,
            string destination,
            XrplAmount amount,
            XrplAmount? sendMax,
            XrplAmount maxSource,
            XrplAmount? deliverMin,
            List<IReadOnlyList<PathElement>> paths,
            bool partialPayment,
            bool limitQuality,
            bool defaultPaths,
            LedgerRules rules)
        {
            bool hasPaths = paths.Count > 0;

            // Before MPTokensV2 an MPT payment is direct: no paths, no other asset, and of the
            // flags only tfPartialPayment.
            bool directMpt = amount.Kind == AmountKind.Mpt && !rules.MPTokensV2;
            if (directMpt && (limitQuality || !defaultPaths))
                return "temINVALID_FLAG";
            if (directMpt && hasPaths)
                return "temMALFORMED";
            if (!rules.MPTokensV2 &&
                ((amount.Kind == AmountKind.Mpt && !XrplAmount.SameAsset(amount.Asset, maxSource.Asset)) ||
                 (amount.Kind != AmountKind.Mpt && maxSource.Kind == AmountKind.Mpt)))
            {
                return "temMALFORMED";
            }

            bool xrpDirect = maxSource.Kind == AmountKind.Xrp && amount.Kind == AmountKind.Xrp;
            if (sendMax != null && StepMath.IsNotPositive(maxSource))
                return "temBAD_AMOUNT";
            if (StepMath.IsNotPositive(amount))
                return "temBAD_AMOUNT";
            // Before temREDUNDANT, where the node looks at it (xahaud: Payment.cpp:154).
            if (IsBadInPayment(maxSource) || IsBadInPayment(amount))
                return "temBAD_CURRENCY";
            if (string.Equals(account, destination, StringComparison.Ordinal) && SameToken(maxSource.Asset, amount.Asset) && !hasPaths)
                return "temREDUNDANT";
            if (xrpDirect && sendMax != null)
                return "temBAD_SEND_XRP_MAX";
            if ((xrpDirect || directMpt) && hasPaths)
                return "temBAD_SEND_XRP_PATHS";
            if (xrpDirect && partialPayment)
                return "temBAD_SEND_XRP_PARTIAL";
            if ((xrpDirect || directMpt) && limitQuality)
                return "temBAD_SEND_XRP_LIMIT";
            if ((xrpDirect || directMpt) && !defaultPaths)
                return "temBAD_SEND_XRP_NO_DIRECT";

            if (deliverMin is { } min)
            {
                if (!partialPayment || StepMath.IsNotPositive(min) || !XrplAmount.SameAsset(min.Asset, amount.Asset) || min > amount)
                    return "temBAD_AMOUNT";
            }

            // fixCleanup3_5_0 (rippled 3.5.0): isCanonical(STPathSet), an element with no field is
            // malformed here rather than in the strand builder, after preclaim has had its say.
            if (rules.FixCleanup3_5_0 && HasEmptyElement(paths))
                return "temBAD_PATH";

            return null;
        }

        private static bool IsBadInPayment(XrplAmount amount) =>
            amount.Kind == AmountKind.Iou && XrplAmount.IsReservedCodeOfPayment(amount.Asset.Currency);

        /// <summary><c>!isCanonical(STPathSet)</c>: some path holds an element with no field at all.</summary>
        private static bool HasEmptyElement(List<IReadOnlyList<PathElement>> paths)
        {
            foreach (IReadOnlyList<PathElement> path in paths)
            {
                foreach (PathElement element in path)
                {
                    if (element.IsEmpty)
                        return true;
                }
            }

            return false;
        }

        /// <summary><c>equalTokens</c>: two assets of the same currency, whoever issued them, or the same MPT.</summary>
        private static bool SameToken(IssuedCurrency a, IssuedCurrency b)
        {
            AmountKind kind = XrplAmount.KindOf(a);
            if (kind != XrplAmount.KindOf(b))
                return false;

            return kind switch
            {
                AmountKind.Xrp => true,
                AmountKind.Mpt => XrplAmount.SameAsset(a, b),
                _ => string.Equals(a.Currency, b.Currency, StringComparison.Ordinal),
            };
        }

        /// <summary>The payment engine: <c>RippleCalc::rippleCalculate</c> and what <c>Payment::doApply</c> makes of it.</summary>
        private static PaymentFlowResult Ripple(
            DexWorld world,
            DexView view,
            PaymentOrder payment,
            string account,
            string destination,
            DexAccount destinationAccount,
            XrplAmount amount,
            XrplAmount maxSource,
            XrplAmount? deliverMin,
            List<IReadOnlyList<PathElement>> paths,
            bool partialPayment,
            bool limitQuality,
            bool defaultPaths,
            LedgerRules rules)
        {
            if (VerifyDepositPreauth(world, payment.CredentialIDs, account, destination, destinationAccount) is { } refused)
                return Refused(world, view, payment.CredentialIDs, refused);

            XrplQuality? limit = limitQuality && StepMath.IsPositive(maxSource)
                ? XrplQuality.FromAmounts(maxSource, amount, rules)
                : null;

            AmmFlowContext ammContext = new AmmFlowContext(account);
            StrandBuilder.Request request = new StrandBuilder.Request
            {
                Source = account,
                Destination = destination,
                Deliver = amount.Asset,
                SendMax = maxSource.Asset,
                LimitQuality = limit,
                OfferCrossing = false,
                AmmContext = ammContext,
                DomainId = payment.DomainID,
            };

            string result;
            FlowResult flow = null;
            try
            {
                (string strandsResult, List<List<FlowStep>> strands) = StrandBuilder.ToStrands(view, request, paths, defaultPaths);
                if (strandsResult != null)
                {
                    result = strandsResult;
                }
                else
                {
                    ammContext.MultiPath = strands.Count > 1;
                    flow = StrandFlow.Run(view, strands, maxSource.Asset, amount, partialPayment, CrossingMode.No, limit, maxSource, ammContext);
                    result = flow.Result;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or OverflowException or DivideByZeroException)
            {
                result = "tecINTERNAL";
            }

            XrplAmount? delivered = null;
            if (result == "tesSUCCESS")
            {
                delivered = flow.Out;
                if (flow.Out != amount && deliverMin is { } min && flow.Out < min)
                    result = "tecPATH_PARTIAL";
            }

            // A retry code costs the fee instead: the paths are the sender's to get right.
            if (result.StartsWith("ter", StringComparison.Ordinal))
                result = "tecPATH_DRY";

            if (result == "tesSUCCESS")
            {
                flow.Sandbox.ApplyTo(view);
                LedgerCheck check = view.EndsAgainstLedgerChecks();
                if (check == LedgerCheck.None)
                    return Applied(world, view, result, delivered, flow.In);

                PaymentFlowResult against = Applied(world, new DexView(world, rules), "tecINTERNAL", null, null);
                against.FailedCheck = check;
                return against;
            }

            if (result.StartsWith("tec", StringComparison.Ordinal))
                return Applied(world, new DexView(world, rules), result, null, null);

            return NotApplied(world.Snapshot, result, world.Trace);
        }

        /// <summary>A direct XRP payment: the sender keeps its reserve, and the destination's deposit authorization holds.</summary>
        private static PaymentFlowResult DirectXrp(
            DexWorld world,
            DexView view,
            PaymentOrder payment,
            string account,
            string destination,
            DexAccount destinationAccount,
            XrplAmount amount,
            ulong fee,
            string feePayer)
        {
            DexSnapshot snapshot = world.Snapshot;
            DexAccount source = world.Accounts[account];
            decimal reserve = snapshot.ReserveBase + (decimal)snapshot.ReserveIncrement * view.OwnerCount(account);

            world.Trace?.NativeRead(account);

            // Payment::doApply (rippled #6568): the balance is read before the fee, and only a sender who
            // also pays the fee must keep it; with a delegate or fee sponsor paying, the reserve alone.
            bool accountIsPayer = string.Equals(feePayer, account, StringComparison.Ordinal);
            decimal required = amount.StMantissa + (accountIsPayer ? Math.Max(reserve, fee) : reserve);
            if (source.Balance < required)
                return Applied(world, new DexView(world, view.Rules), "tecUNFUNDED_PAYMENT", null, null);

            if (world.PoolAccounts.Contains(destination))
                return Applied(world, new DexView(world, view.Rules), "tecNO_PERMISSION", null, null);

            // A payment of no more than the base reserve passes the deposit authorization of an account that holds no
            // more than that: only where the authorization would refuse does the destination's balance decide.
            if (world.Trace != null && amount.StMantissa <= snapshot.ReserveBase &&
                VerifyDepositPreauth(world, payment.CredentialIDs, account, destination, destinationAccount) != null)
            {
                world.Trace.NativeRead(destination);
            }

            if ((amount.StMantissa > snapshot.ReserveBase || destinationAccount.Balance > snapshot.ReserveBase) &&
                VerifyDepositPreauth(world, payment.CredentialIDs, account, destination, destinationAccount) is { } refused)
            {
                return Refused(world, view, payment.CredentialIDs, refused);
            }

            view.Send(account, string.Empty, amount);
            view.Send(string.Empty, destination, amount);
            return Applied(world, view, "tesSUCCESS", amount, amount);
        }

        /// <summary>
        /// <c>verifyDepositPreauth</c>: expired credentials refuse the payment; then a destination
        /// with deposit authorization takes only from itself, from the accounts it preauthorized,
        /// and from a sender presenting a set of credentials it preauthorized.
        /// </summary>
        private static string VerifyDepositPreauth(
            DexWorld world,
            List<string> credentialIds,
            string account,
            string destination,
            DexAccount destinationAccount)
        {
            foreach (string id in credentialIds ?? new List<string>())
            {
                if (world.CredentialsById.TryGetValue(id, out DexCredential credential) && world.Expired(credential))
                    return "tecEXPIRED";
            }

            if (!destinationAccount.DepositAuth || string.Equals(account, destination, StringComparison.Ordinal))
                return null;

            foreach (string preauthorized in destinationAccount.DepositPreauthorized ?? Array.Empty<string>())
            {
                if (string.Equals(preauthorized, account, StringComparison.Ordinal))
                    return null;
            }

            if (credentialIds == null)
                return "tecNO_PERMISSION";

            return PreauthorizedCredentials(world, credentialIds, destinationAccount) ? null : "tecNO_PERMISSION";
        }

        /// <summary><c>authorizedDepositPreauth</c>: the credentials presented, as a set of issuer and type, are one the destination preauthorized.</summary>
        private static bool PreauthorizedCredentials(DexWorld world, List<string> credentialIds, DexAccount destinationAccount)
        {
            HashSet<(string Issuer, string Type)> presented = new HashSet<(string Issuer, string Type)>();
            foreach (string id in credentialIds)
            {
                DexCredential credential = world.CredentialsById[id];
                if (!presented.Add((credential.Issuer, credential.CredentialType.ToUpperInvariant())))
                    return false;
            }

            foreach (IReadOnlyList<DexCredentialType> set in destinationAccount.DepositPreauthorizedCredentials ?? Array.Empty<IReadOnlyList<DexCredentialType>>())
            {
                HashSet<(string Issuer, string Type)> accepted = new HashSet<(string Issuer, string Type)>();
                foreach (DexCredentialType type in set ?? Array.Empty<DexCredentialType>())
                    accepted.Add((type.Issuer, type.CredentialType?.ToUpperInvariant()));

                if (accepted.SetEquals(presented))
                    return true;
            }

            return false;
        }

        private static PaymentFlowResult Applied(DexWorld world, DexView final, string result, XrplAmount? delivered, XrplAmount? paid) =>
            new PaymentFlowResult(result, true, delivered, paid, LedgerChanges.Collect(world, final));

        private static PaymentFlowResult NotApplied(DexSnapshot snapshot, string result, DexTrace trace) =>
            new PaymentFlowResult(result, false, null, null, LedgerChanges.Unchanged(snapshot, trace));
    }

    /// <summary>What a <c>Payment</c> would do, as <see cref="PaymentFlow"/> computes it.</summary>
#if XAHAU_ENGINE
    internal
#else
    public
#endif
    sealed class PaymentFlowResult
    {
        internal PaymentFlowResult(
            string engineResult,
            bool applied,
            XrplAmount? delivered,
            XrplAmount? paid,
            LedgerChanges changes)
        {
            EngineResult = engineResult;
            Applied = applied;
            DeliveredAmount = delivered;
            Paid = paid;
            Offers = changes.Offers;
            Pools = changes.Pools;
            BalanceChanges = changes.Balances;
            TrustLines = changes.TrustLines;
            MpTokens = changes.MpTokens;
            NeedsDeeperBooks = changes.ReachedPartialBook;
            Fills = changes.Fills;
            Passes = changes.Passes;
            _after = changes.After;
            _traced = changes.Traced;
        }

        private readonly Lazy<DexSnapshot> _after;

        private readonly TracedChanges _traced;

        /// <summary>The holdings the transaction wrote, before and after; null without a recorder.</summary>
        internal IReadOnlyList<FinalBalance> FinalBalances => _traced?.Balances;

        /// <summary>How many ledger entries the transaction changes; null without a recorder.</summary>
        internal TouchedCount Touched => _traced?.Count;

        /// <summary>The check of the node that made the result <c>tecINTERNAL</c>.</summary>
        internal LedgerCheck FailedCheck { get; set; }

        /// <summary>
        /// The snapshot as the payment leaves it, to evaluate the next transaction against: the
        /// balances after the fee and the payment, the sender's <c>Sequence</c> moved on (or its
        /// ticket consumed), owner counts, trust lines created and deleted, offers crossed or
        /// removed, the pools' and MPTs' balances, and the destination account when the payment
        /// creates it. The evaluated snapshot itself when the payment is not <see cref="Applied"/>.
        /// </summary>
        /// <remarks>
        /// Built on first read. Its index is derived from the evaluated snapshot's, so evaluating
        /// against it costs little more than evaluating against the evaluated snapshot again. It
        /// is only as complete as that snapshot: what it does not hold, the payment cannot write
        /// back. rippled gives a created account the sequence of the ledger it lands in, which is not known
        /// offline: it is taken to be the ledger after <see cref="DexSnapshot.LedgerSequence"/>, the earliest
        /// a transaction submitted after the read can land in.
        /// The transaction's <c>Sequence</c> is taken as given: the engine does not check it
        /// against the account's, as the node does with <c>tefPAST_SEQ</c> and <c>terPRE_SEQ</c>.
        /// </remarks>
        public DexSnapshot SnapshotAfter => _after.Value;

        /// <summary>The node's result, such as <c>tesSUCCESS</c>, <c>tecPATH_PARTIAL</c>, <c>tecPATH_DRY</c> or a <c>tem</c> code.</summary>
        public string EngineResult { get; }

        /// <summary>Whether the transaction reaches a ledger and its fee is charged: <c>tes</c> and <c>tec</c> results.</summary>
        public bool Applied { get; }

        /// <summary>What the destination received (<c>delivered_amount</c>); null unless the payment succeeds.</summary>
        public XrplAmount? DeliveredAmount { get; }

        /// <summary>What the sender spent in the SendMax asset, transfer fees included; null unless the payment succeeds.</summary>
        public XrplAmount? Paid { get; }

        /// <summary>The snapshot's offers that were crossed or removed.</summary>
        public IReadOnlyList<OfferChange> Offers { get; }

        /// <summary>The AMM pools the payment went through.</summary>
        public IReadOnlyList<AmmPoolChange> Pools { get; }

        /// <summary>How every account's balances moved, the fee included, as the metadata will record them.</summary>
        /// <remarks>
        /// The fee of a delegate or a fee sponsor moves only if the snapshot holds that account; the
        /// loader reads it. A fee paid from a pre-funded sponsorship comes from the <c>Sponsorship</c>
        /// entry, which the engine does not model: it is taken from the sponsor's account here.
        /// </remarks>
        public IReadOnlyList<BalanceChange> BalanceChanges { get; }

        /// <summary>The trust lines the payment created or deleted.</summary>
        public IReadOnlyList<TrustLineChange> TrustLines { get; }

        /// <summary>The MPTokens the payment created: an offer owner's, paid an MPT it held none of.</summary>
        public IReadOnlyList<MpTokenChange> MpTokens { get; }

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether the node may cross offers the snapshot does not have, so the result is not to be
        /// relied on. The engine saw past what was read of a book held in part
        /// (<see cref="DexSnapshot.PartialBooks"/>), or turned to a book that a snapshot read from
        /// a node never read, as when a chain sells back what it bought. It stays true for every
        /// later result evaluated against this one's <see cref="SnapshotAfter"/>.
        /// </summary>
        /// <remarks>
        /// On the first result of a freshly read snapshot, read it again, deeper
        /// (<see cref="DexSnapshotOptions.BookDepth"/>). Later in a chain, deepening the snapshot of
        /// the first transaction does not help: that load never reads a book only a later transaction
        /// turns to. Read a snapshot for this transaction from the present ledger, once the earlier
        /// ones are in it, and read deeper if the flag is still set.
        /// </remarks>
#pragma warning restore CS1574
        public bool NeedsDeeperBooks { get; }

        /// <summary>
        /// The offers and pool slices the engine took, in the order it took them: pass by pass,
        /// and within a pass by the position of the book in the strand. Empty when the
        /// transaction fails, since nothing it took stays.
        /// </summary>
        public IReadOnlyList<OfferFill> Fills { get; }

        /// <summary>
        /// Every strand the engine tried, pass by pass, and how it fared - including the passes
        /// of a transaction that failed, which say why it found no liquidity.
        /// </summary>
        public IReadOnlyList<FlowPass> Passes { get; }
    }
}
