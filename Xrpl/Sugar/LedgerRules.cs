#nullable disable
using Xrpl.BinaryCodec.Numbers;

namespace Xrpl.Sugar
{
    /// <summary>
    /// The amendments that change how rippled computes lending, vault and AMM amounts: which
    /// <c>Number</c> rounding the ledger uses and which fixes apply. Defaults are the newest rules.
    /// </summary>
#if XAHAU_ENGINE
    internal
#else
    public
#endif
    sealed partial class LedgerRules
    {
#pragma warning disable CS1591 // the constructor the compiler declared until the copy constructor was added
        public LedgerRules()
        {
        }
#pragma warning restore CS1591

        /// <summary>A copy to change with an object initializer, which <c>MemberwiseClone</c> does not allow.</summary>
        private LedgerRules(LedgerRules source)
        {
            FixCleanup3_1_3 = source.FixCleanup3_1_3;
            FixCleanup3_2_0 = source.FixCleanup3_2_0;
            FixCleanup3_3_0 = source.FixCleanup3_3_0;
            FixCleanup3_4_0 = source.FixCleanup3_4_0;
            FixCleanup3_5_0 = source.FixCleanup3_5_0;
            FixCleanup3_5_0Known = source.FixCleanup3_5_0Known;
            LargeNumbers = source.LargeNumbers;
            FixAMMv1_1 = source.FixAMMv1_1;
            FixAMMv1_2 = source.FixAMMv1_2;
            FixAMMv1_3 = source.FixAMMv1_3;
            MPTokensV2 = source.MPTokensV2;
            FixReducedOffersV2 = source.FixReducedOffersV2;
            FixFillOrKill = source.FixFillOrKill;
            LendingProtocolV1_1 = source.LendingProtocolV1_1;
            OutsideTransaction = source.OutsideTransaction;
            AmbientRounding = source.AmbientRounding;
            AmountsBeforeNumber = source.AmountsBeforeNumber;
            LockedBalances = source.LockedBalances;
            LayeredDebits = source.LayeredDebits;
        }

        /// <summary>
        /// Whether <c>fixCleanup3_2_0</c> is enabled: the rounded target state after a payment
        /// rounds principal up and interest down, and <c>(1 + r)^n - 1</c> is evaluated without
        /// cancellation for tiny rates. Before it, both round to nearest.
        /// </summary>
        public bool FixCleanup3_2_0 { get; init; } = true;

        /// <summary>
        /// Whether <c>fixCleanup3_1_3</c> is enabled: the amount of a loan payment is rounded
        /// toward zero to the loan's scale before the overpayment is taken from it.
        /// </summary>
        public bool FixCleanup3_1_3 { get; init; } = true;

        /// <summary>
        /// Whether <c>fixCleanup3_3_0</c> is enabled, which selects the <c>Number</c> rounding the
        /// ledger computes with (<see cref="NumberMantissaScale.Large330"/>).
        /// </summary>
        public bool FixCleanup3_3_0 { get; init; } = true;

        /// <summary>
        /// Whether <c>fixCleanup3_4_0</c> is enabled: a payment made exactly at
        /// <c>NextPaymentDueDate</c> is on time. Before it, it counts as late.
        /// </summary>
        public bool FixCleanup3_4_0 { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether <c>fixCleanup3_5_0</c> is enabled: a direct MPT payment and an MPT sent through
        /// its issuer charge the transfer fee in exact integer arithmetic, rounded up; an XRP amount
        /// beyond the ledger's range no longer aborts <c>ceilOut</c>; <c>divRound</c> takes an MPT
        /// operand through <c>Number</c>; <c>LoanSet</c> refuses a value field out of the asset's
        /// range with <c>tecPRECISION_LOSS</c>; and a vault withdrawal from one holder to another
        /// pays the asset's transfer fee.
        /// </summary>
        /// <remarks>
        /// rippled 3.5.0 reads the amendment outside a transaction as enabled
        /// (<c>resultIfNoRules</c>), so path finding on such a node follows it whatever the ledger
        /// records. <see cref="FromNodeAsync"/> tells such a node from an older one by whether its
        /// <c>feature</c> list names the amendment.
        /// </remarks>
#pragma warning restore CS1574
        public bool FixCleanup3_5_0 { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether SingleAssetVault, LendingProtocol or MPTokensV2 is enabled, which switches
        /// rippled's <c>Number</c> to the large mantissa. Lending and vaults imply it; AMM arithmetic
        /// follows it. <see cref="FromNodeAsync"/> derives it from those amendments; set by hand, it
        /// selects the scale on its own, as rippled's tests do through <c>setMantissaScale</c>.
        /// </summary>
#pragma warning restore CS1574
        public bool LargeNumbers { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether <c>fixAMMv1_1</c> is enabled: AMM swaps round in the pool's favour, a pool offer
        /// beside an order book is sized from its coarser side, a single-path AMM offer in offer
        /// crossing accounts for the transfer fee, and a withdrawal by the only liquidity provider
        /// first aligns the pool's LP token balance with the provider's.
        /// </summary>
        /// <remarks>
        /// rippled retired the amendment (<c>XRPL_RETIRE_FIX(AMMv1_1)</c>, rippled #8226): a node
        /// runs it whatever the ledger records, so <see cref="FromNodeAsync"/> always sets it.
        /// Set it to false by hand only to replay the behaviour before the amendment.
        /// </remarks>
#pragma warning restore CS1574
        public bool FixAMMv1_1 { get; init; } = true;

        /// <summary>
        /// Whether <c>fixAMMv1_2</c> is enabled: when a pool cannot be brought to the order book's
        /// quality, its largest offer is still taken if it beats the book.
        /// </summary>
        public bool FixAMMv1_2 { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether <c>fixAMMv1_3</c> is enabled: AMM deposits and withdrawals round against the
        /// trader. <see cref="AmmLiquidity"/> follows these rules only.
        /// </summary>
#pragma warning restore CS1574
        public bool FixAMMv1_3 { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether <c>MPTokensV2</c> is enabled, which refuses a withdrawal that empties a pool
        /// side without its LP tokens or the other side. On a node it also selects the large
        /// <c>Number</c> mantissa, which <see cref="FromNodeAsync"/> records in <see cref="LargeNumbers"/>.
        /// </summary>
#pragma warning restore CS1574
        public bool MPTokensV2 { get; init; }

        /// <summary>
        /// Whether <c>fixReducedOffersV2</c> is enabled: an offer cut down to an input limit is
        /// sized with <c>ceilInStrict</c>, rounded down, instead of <c>ceilIn</c>.
        /// </summary>
        public bool FixReducedOffersV2 { get; init; } = true;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether <c>fixFillOrKill</c> is enabled: a fill-or-kill offer without <c>tfSell</c> must
        /// receive all of its <c>TakerPays</c>, not spend all of its <c>TakerGets</c>.
        /// </summary>
        /// <remarks>
        /// rippled retired the amendment (<c>XRPL_RETIRE_FIX(FillOrKill)</c>, rippled #7366): a node
        /// runs it whatever the ledger records, so <see cref="FromNodeAsync"/> always sets it.
        /// Set it to false by hand only to replay the behaviour before the amendment.
        /// </remarks>
#pragma warning restore CS1574
        public bool FixFillOrKill { get; init; } = true;

        /// <summary>
        /// Whether <c>LendingProtocolV1_1</c> is enabled: a closed-ended vault takes deposits only
        /// in its subscription phase and pays out nothing in its investment phase.
        /// </summary>
        public bool LendingProtocolV1_1 { get; init; } = true;

        /// <summary>The arithmetic rippled uses under these amendments.</summary>
        internal NumberContext Context =>
            (OutsideTransaction
                ? NumberContext.ForAmendments(true, true, true)
                : NumberContext.ForAmendments(LargeNumbers,FixCleanup3_2_0, FixCleanup3_3_0)).WithRounding(AmbientRounding);

        /// <summary>
        /// Whether the code runs outside a transaction, as <c>ripple_path_find</c> does: rippled
        /// then has no current transaction rules, so every check made through them sees its
        /// amendment disabled, and <c>Number</c> keeps its default, large scale.
        /// </summary>
        internal bool OutsideTransaction { get; private set; }

        /// <summary>
        /// Whether the current transaction rules are set. <c>Transactor::operator()</c> sets them
        /// for every <c>doApply</c>, whatever <c>useRulesGuards</c> decides for the other steps, so
        /// only code outside a transaction sees them unset.
        /// </summary>
        private bool CurrentRulesSet => !OutsideTransaction;

        /// <summary>
        /// <c>fixAMMv1_1</c> as <c>swapAssetIn</c> and <c>swapAssetOut</c> read it. rippled 3.4.1
        /// reads it from the current transaction rules, so <c>ripple_path_find</c> swaps without it.
        /// rippled 3.5.0 retired the amendment (#8226) and swaps with its rounding outside a
        /// transaction too; <see cref="FixCleanup3_5_0Known"/> tells the two nodes apart, and rules
        /// built by hand keep the 3.4.1 behaviour.
        /// </summary>
        internal bool CurrentFixAMMv1_1 => FixAMMv1_1 && (CurrentRulesSet || FixCleanup3_5_0Known == true);

        /// <summary><c>fixAMMv1_3</c> as an offer's <c>checkInvariant</c> reads it: from the current transaction rules.</summary>
        internal bool CurrentFixAMMv1_3 => CurrentRulesSet && FixAMMv1_3;

        /// <summary><c>fixReducedOffersV2</c> as an offer's <c>limitIn</c> reads it: from the current transaction rules.</summary>
        internal bool CurrentFixReducedOffersV2 => CurrentRulesSet && FixReducedOffersV2;

        /// <summary>
        /// <c>fixCleanup3_5_0</c> as <c>isFeatureEnabled(fixCleanup3_5_0, true)</c> reads it: from
        /// the current transaction rules, and outside a transaction enabled on a node that has it.
        /// </summary>
        internal bool CurrentFixCleanup3_5_0 => OutsideTransaction ? FixCleanup3_5_0Known ?? FixCleanup3_5_0 : FixCleanup3_5_0;

#pragma warning disable CS1574 // names a member that only Xrpl has
        /// <summary>
        /// Whether the node knows <c>fixCleanup3_5_0</c>: rippled 3.5.0 on. A node before it runs
        /// the old code outside a transaction too. Set only by <see cref="FromFeatures"/>, from whether
        /// the response names the amendment, whatever its state; null for
        /// rules built by hand, which then follow <see cref="FixCleanup3_5_0"/> there as well.
        /// </summary>
#pragma warning restore CS1574
        internal bool? FixCleanup3_5_0Known { get; init; }

        /// <summary>These rules as code outside a transaction sees them.</summary>
        internal LedgerRules OutsideOfTransaction()
        {
            LedgerRules copy = (LedgerRules)MemberwiseClone();
            copy.OutsideTransaction = true;
            return copy;
        }

        /// <summary>
        /// The <c>Number</c> rounding mode in effect outside any guard. A node processes a
        /// transaction to nearest; the tests replay rippled's vectors in every mode.
        /// </summary>
        internal NumberRounding AmbientRounding { get; set; } = NumberRounding.ToNearest;

        /// <summary>
        /// Token amounts are computed without <c>fixUniversalNumber</c>: digits past the sixteenth are cut, and a sum is
        /// aligned to the larger exponent before it is added. <c>Number</c> keeps rounding as <see cref="AmbientRounding"/>
        /// says. False for the XRP Ledger.
        /// </summary>
        internal bool AmountsBeforeNumber { get; init; }

        /// <summary>
        /// <c>PaychanAndEscrowForTokens</c>, which the XRP Ledger does not have: what escrows and channels lock on a trust line cannot be spent.
        /// False for the XRP Ledger.
        /// </summary>
        internal bool LockedBalances { get; init; }

        /// <summary>
        /// The debits of a trust line are kept for each layer in a payment and added one layer after the other, which shows
        /// in the digits that are cut or rounded. False for the XRP Ledger.
        /// </summary>
        internal bool LayeredDebits { get; init; }

        /// <summary>The rounding with which a token amount is built.</summary>
        internal NumberRounding AmountRounding => AmountsBeforeNumber ? NumberRounding.TowardsZero : AmbientRounding;

        /// <summary>
        /// These rules with <c>MPTokensV2</c> on, which also takes <c>Number</c> to its large
        /// scale: a node that runs the amendment as a <c>[features]</c> preset.
        /// </summary>
        internal LedgerRules WithMPTokensV2() => new LedgerRules(this) { LargeNumbers = true, MPTokensV2 = true };

        /// <summary>These rules with <paramref name="rounding"/> as the ambient mode, as a <c>Number::setround</c> scope sees them.</summary>
        internal LedgerRules WithRounding(NumberRounding rounding)
        {
            LedgerRules copy = (LedgerRules)MemberwiseClone();
            copy.AmbientRounding = rounding;
            return copy;
        }
    }
}
