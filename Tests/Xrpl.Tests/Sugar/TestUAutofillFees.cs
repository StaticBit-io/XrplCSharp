using Microsoft.VisualStudio.TestTools.UnitTesting;

using System.Text.Json.Nodes;

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.BinaryCodec.Numbers;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Enums;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Wallet;

namespace XrplTests.Xrpl.Sugar;

[TestClass]
public class TestUAutofillFees
{
    private const string MAINNET_BASE_FEE = "0.000012"; // 12 drops, 8 chars (mainnet/testnet)
    private const string DEVNET_BASE_FEE = "0.0000012"; // 1.2 drops → rounded up to 2 drops * 12 = 24 drops (devnet with correction)
    private const uint RESERVE_INC = 2000000; // 2 XRP in drops

    #region BaseFee Tests

    [TestMethod]
    public async Task TestUCalculateFee_StandardPayment_ReturnsBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = CreatePaymentTx();

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        Assert.AreEqual("12", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_DevnetMultiplier_AppliesCorrection()
    {
        // Note: Devnet detection relies on GetFeeXrp returning a 9-char string (7 digits after dot).
        // With mock returning double, trailing zeros are lost: "0.0000010" → "0.000001" (8 chars).
        // Therefore multiplier is NOT applied in this unit test. Integration tests should verify real devnet behavior.
        var client = new FeeTestClient(DEVNET_BASE_FEE, RESERVE_INC);
        var tx = CreatePaymentTx();

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // DEVNET_BASE_FEE "0.0000012" → 1.2 drops → GetFeeXrp rounds up to 2 drops
        // Below 10 drops, so devnet multiplier (12x) IS applied: 2 * 12 = 24 drops
        Assert.AreEqual("24", tx["Fee"]);
    }

    #endregion

    #region Multisig Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_Multisig_AddsSignerFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = CreatePaymentTx();

        await client.CalculateFeePerTransactionType(tx, signersCount: 2);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // signerFee = ScaleValue(netFeeDrops, signersCount) = 12 * 2 = 24
        // Total = baseFee + signerFee = 12 + 24 = 36
        Assert.AreEqual("36", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Multisig_ZeroSigners_NoExtraFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = CreatePaymentTx();

        await client.CalculateFeePerTransactionType(tx, signersCount: 0);

        Assert.AreEqual("12", tx["Fee"]);
    }

    #endregion

    #region EscrowFinish Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_EscrowFinishWithFulfillment_UsesFormula()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "EscrowFinish",
            ["Account"] = "rTestAccount",
            ["Owner"] = "rOwner",
            ["OfferSequence"] = 1,
            ["Fulfillment"] = "A0028000" // 8 hex chars = 4 bytes
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // rippled EscrowFinish::calculateBaseFee: 12 × (33 + 4 bytes / 16), integer division = 396
        Assert.AreEqual("396", tx["Fee"]);
    }

    /// <summary>
    /// rippled divides the fulfillment size by 16 in integers; a decimal quotient charged up to
    /// one base fee more whenever the size was not a multiple of 16 bytes.
    /// </summary>
    [TestMethod]
    [DataRow(15, "396")]
    [DataRow(16, "408")]
    [DataRow(17, "408")]
    [DataRow(32, "420")]
    public async Task TestUCalculateFee_EscrowFinishWithFulfillment_DividesSizeLikeRippled(int bytes, string expectedFee)
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "EscrowFinish",
            ["Account"] = "rTestAccount",
            ["Owner"] = "rOwner",
            ["OfferSequence"] = 1,
            ["Fulfillment"] = new string('A', bytes * 2)
        };

        await client.CalculateFeePerTransactionType(tx);

        // 12 × (33 + floor(bytes / 16))
        Assert.AreEqual(expectedFee, tx["Fee"]);
    }

    #endregion

    #region Reserve Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_AccountDelete_UsesReserveFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AccountDelete",
            ["Account"] = "rTestAccount",
            ["Destination"] = "rDestination"
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        Assert.AreEqual("2000000", tx["Fee"]); // Reserve fee
    }

    /// <summary>
    /// rippled Transactor::checkFee requires scaleFeeLoad(calculateBaseFee), and for a
    /// reserve-priced type calculateBaseFee is the reserve: under load the reserve at face value
    /// is refused with telINSUF_FEE_P.
    /// </summary>
    [TestMethod]
    [DataRow("AccountDelete", 2.0, "4000000")]
    [DataRow("AMMCreate", 2.0, "4000000")]
    [DataRow("LedgerStateFix", 1.03515625, "2070313")] // 2,070,312.5 rounded up
    public async Task TestUCalculateFee_ReservePriced_ScalesByLoadFactor(string transactionType, double loadFactor, string expectedFee)
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoadFactor = loadFactor };
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = transactionType,
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual(expectedFee, tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_ReservePriced_CushionIsNotApplied()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { feeCushion = 1.2 };
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AccountDelete",
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("2000000", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_ReservePriced_CapBoundsOnlyTheLoadSurcharge()
    {
        // 2 XRP x 10 = 20 XRP before the cap; the cap of 50 drops is allowed on top of the reserve.
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC, maxFeeXRP: "0.000050") { LoadFactor = 10 };
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AccountDelete",
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("2000050", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_AMMCreate_UsesReserveFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AMMCreate",
            ["Account"] = "rTestAccount",
            ["Amount"] = new Dictionary<string, object> { ["value"] = "100" },
            ["Amount2"] = new Dictionary<string, object> { ["value"] = "100" },
            ["TradingFee"] = 100
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        Assert.AreEqual("2000000", tx["Fee"]);
    }

    #endregion

    #region Batch Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_Batch_CalculatesCorrectly()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = "rTestAccount",
            ["RawTransactions"] = new JsonArray
            {
                new JsonObject
                {
                    ["RawTransaction"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = "rAccount1"
                    }
                },
                new JsonObject
                {
                    ["RawTransaction"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = "rAccount2"
                    }
                }
            }
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // 2 base + 2 inner payments + 2 BatchSigners (rAccount1, rAccount2) = 24 + 24 + 24
        Assert.AreEqual("72", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_WithReserveInner_AddsReserveFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = "rTestAccount",
            ["RawTransactions"] = new JsonArray
            {
                new JsonObject
                {
                    ["RawTransaction"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = "rAccount1"
                    }
                },
                new JsonObject
                {
                    ["RawTransaction"] = new JsonObject
                    {
                        ["TransactionType"] = "AMMCreate",
                        ["Account"] = "rAccount2"
                    }
                }
            }
        };

        await client.CalculateFeePerTransactionType(tx);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // 2 base + Payment + AMMCreate + 2 BatchSigners = 24 + 12 + 2000000 + 24
        Assert.AreEqual("2000060", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_InnerEscrowFinishWithFulfillment_UsesItsOwnFormula()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = BatchOf("rTestAccount", Inner("EscrowFinish", "rTestAccount", ("Fulfillment", new string('A', 72))));

        await client.CalculateFeePerTransactionType(tx);

        // 2 base + EscrowFinish priced alone: 12 × (33 + 36 bytes / 16) = 420; the inner is
        // the outer account's own, so no BatchSigner is expected.
        Assert.AreEqual("444", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_WithReserveInner_ReserveIsNotCapped()
    {
        // A cap at the owner reserve itself, as on a standalone genesis: capping the Batch whole
        // would leave it below the reserve its AMMCreate inner has to pay.
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC, maxFeeXRP: "2");
        var tx = BatchOf("rTestAccount", Inner("Payment", "rAccount1"), Inner("AMMCreate", "rAccount2"));

        await client.CalculateFeePerTransactionType(tx);

        // 2 base + Payment + AMMCreate + 2 BatchSigners = 24 + 12 + 2000000 + 24
        Assert.AreEqual("2000060", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_WithReserveInner_ScalesTheReserveByLoadFactor()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoadFactor = 2 };
        var tx = BatchOf("rTestAccount", Inner("Payment", "rAccount1"), Inner("AMMCreate", "rAccount2"));

        await client.CalculateFeePerTransactionType(tx);

        // Base fee 24 drops at load 2: 2 base + Payment + AMMCreate (2 XRP x 2) + 2 BatchSigners
        // = 48 + 24 + 4000000 + 48
        Assert.AreEqual("4000120", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_WithReserveInner_CapsTheLoadScaledPart()
    {
        // 50 drops of cap; the load-scaled part (24 + 12 + 24 = 60 drops) is held to it, and the
        // reserve is added on top.
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC, maxFeeXRP: "0.000050");
        var tx = BatchOf("rTestAccount", Inner("Payment", "rAccount1"), Inner("AMMCreate", "rAccount2"));

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("2000050", tx["Fee"]);
    }

    /// <summary>
    /// rippled LoanSet::calculateBaseFee charges for the signatures present in
    /// CounterpartySignature, which a Batch inner never carries: the counterparty signs its
    /// BatchSigner instead, and Batch::calculateBaseFeeImpl already charges for that.
    /// </summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    public async Task TestUCalculateFee_Batch_InnerLoanSet_CostsBaseFee(int counterpartySignerEntries)
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = counterpartySignerEntries > 0 ? CreateSignerList(counterpartySignerEntries) : null
        };
        var tx = BatchOf("rRoot", InnerLoanSet("rRoot", "rBorrower"));

        await client.CalculateFeePerTransactionType(tx);

        // 2 base + LoanSet at base + rBorrower's BatchSigner = 24 + 12 + 12
        Assert.AreEqual("48", tx["Fee"]);
        Assert.AreEqual(0, client.AccountInfoCalls);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_TwoInnerLoanSets_EachCostsBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = CreateSignerList(2)
        };
        var tx = BatchOf("rRoot", InnerLoanSet("rRoot", "rBorrower1"), InnerLoanSet("rRoot", "rBorrower2"));

        await client.CalculateFeePerTransactionType(tx);

        // 2 base + 2 LoanSets at base + 2 BatchSigners = 24 + 24 + 24
        Assert.AreEqual("72", tx["Fee"]);
        Assert.AreEqual(0, client.AccountInfoCalls);
    }

    private static JsonObject InnerLoanSet(string account, string counterparty)
    {
        JsonObject inner = Inner("LoanSet", account,
            ("LoanBrokerID", "0000000000000000000000000000000000000000000000000000000000000001"),
            ("Counterparty", counterparty));
        inner["RawTransaction"]!["Flags"] = (uint)XrplGlobalFlags.tfInnerBatchTxn;
        return inner;
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_CountsBatchSignersLikeRippled()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = BatchOf("rRoot",
            Inner("Payment", "rA"),
            Inner("Payment", "rB"),
            Inner("Payment", "rC"));
        tx["BatchSigners"] = new JsonArray
        {
            new JsonObject { ["BatchSigner"] = new JsonObject { ["Account"] = "rA", ["SigningPubKey"] = "02AB", ["TxnSignature"] = "30" } },
            new JsonObject
            {
                ["BatchSigner"] = new JsonObject
                {
                    ["Account"] = "rB",
                    ["Signers"] = new JsonArray
                    {
                        new JsonObject { ["Signer"] = new JsonObject { ["Account"] = "rB1" } },
                        new JsonObject { ["Signer"] = new JsonObject { ["Account"] = "rB2" } }
                    }
                }
            }
        };

        await client.CalculateFeePerTransactionType(tx);

        // rippled Batch::calculateBaseFeeImpl: 2 base + 3 inners + signatures (rA 1, rB's 2
        // nested signers, rC not signed yet counted as 1) = 24 + 36 + 48
        Assert.AreEqual("108", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_NestedBatch_ThrowsValidation()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = BatchOf("rTestAccount", Inner("Batch", "rTestAccount"));

        await Helper.ThrowsExceptionAsync<ValidationException>(async () =>
        {
            await client.CalculateFeePerTransactionType(tx);
        });
    }

    private static JsonObject Inner(string transactionType, string account, params (string Name, string Value)[] fields)
    {
        var raw = new JsonObject
        {
            ["TransactionType"] = transactionType,
            ["Account"] = account
        };
        foreach (var (name, value) in fields)
            raw[name] = value;
        return new JsonObject { ["RawTransaction"] = raw };
    }

    private static Dictionary<string, object> BatchOf(string account, params JsonObject[] inners)
    {
        var raw = new JsonArray();
        foreach (JsonObject inner in inners)
            raw.Add(inner);
        return new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = account,
            ["RawTransactions"] = raw
        };
    }

    [TestMethod]
    public async Task TestUCalculateFee_Batch_NoRawTransactions_ThrowsValidation()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = "rTestAccount"
        };

        await Helper.ThrowsExceptionAsync<ValidationException>(async () =>
        {
            await client.CalculateFeePerTransactionType(tx);
        });
    }

    #endregion

    #region ConfidentialMPT Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_ConfidentialMPTSend_AppliesConfidentialMultiplier()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "ConfidentialMPTSend",
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx);

        // rippled: Transactor::calculateBaseFee(view, tx, kConfidentialFeeMultiplier)
        // = base * 1 + base * 9 = base * 10 = 120
        Assert.AreEqual("120", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_ConfidentialMPTClawback_Multisig_AddsSignerFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "ConfidentialMPTClawback",
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx, signersCount: 2);

        // base * (1 + 2 signers) + base * 9 = 36 + 108 = 144
        Assert.AreEqual("144", tx["Fee"]);
    }

    [TestMethod]
    [DataRow("ConfidentialMPTMirrorUpdate")]
    [DataRow("ConfidentialMPTHolderKeyUpdate")]
    public async Task TestUCalculateFee_KeyRotation_AppliesConfidentialMultiplier(string transactionType)
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = transactionType,
            ["Account"] = "rTestAccount"
        };

        await client.CalculateFeePerTransactionType(tx);

        // Both transactors override calculateBaseFee with kConfidentialFeeMultiplier: base * 10
        Assert.AreEqual("120", tx["Fee"]);
    }

    #endregion

    #region LoanSet Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_UsesCounterpartySignerListSize()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = CreateSignerList(3)
        };
        var tx = CreateLoanSetTx();

        await client.CalculateFeePerTransactionType(tx);

        // base * (1 + 3 counterparty signers) = 48
        Assert.AreEqual("48", tx["Fee"]);
        Assert.AreEqual(1, client.AccountInfoCalls);
        // A signer list set in the last ledger is not in `validated` yet; missing it would underpay.
        Assert.AreEqual(LedgerIndexType.Current, client.LastAccountInfoRequest?.LedgerIndex?.LedgerIndexType);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_CounterpartyWithoutSignerList_ChargesOneSignature()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = CreateLoanSetTx();

        await client.CalculateFeePerTransactionType(tx);

        // base * (1 + 1 counterparty signature) = 24
        Assert.AreEqual("24", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_ExistingCounterpartySignature_CountsActualSigners()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC);
        var tx = CreateLoanSetTx();
        tx["CounterpartySignature"] = new JsonObject
        {
            ["Signers"] = new JsonArray
            {
                new JsonObject { ["Signer"] = new JsonObject { ["Account"] = "rSigner1" } },
                new JsonObject { ["Signer"] = new JsonObject { ["Account"] = "rSigner2" } }
            }
        };

        await client.CalculateFeePerTransactionType(tx);

        // Signature already present: count it instead of querying the counterparty.
        // base * (1 + 2 signers) = 36
        Assert.AreEqual("36", tx["Fee"]);
        Assert.AreEqual(0, client.AccountInfoCalls);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_InnerBatchFlag_SkipsTheSignerListLookup()
    {
        // A LoanSet autofilled on its own before it goes into a Batch.
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = CreateSignerList(3)
        };
        var tx = CreateLoanSetTx();
        tx["Flags"] = (uint)XrplGlobalFlags.tfInnerBatchTxn;

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("12", tx["Fee"]);
        Assert.AreEqual(0, client.AccountInfoCalls);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_InnerBatchFlagAsEnum_SkipsTheSignerListLookup()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = CreateSignerList(3)
        };
        var tx = CreateLoanSetTx();
        tx["Flags"] = LoanSetFlags.tfInnerBatchTxn;

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("12", tx["Fee"]);
        Assert.AreEqual(0, client.AccountInfoCalls);
    }

    #endregion

    #region Cancellation

    /// <summary>
    /// A cancelled token must stop fee calculation rather than be absorbed by the fallback that
    /// exists for a counterparty account which does not exist yet.
    /// </summary>
    /// <remarks>
    /// Both lookups sit behind a broad catch, so without an exception filter the
    /// OperationCanceledException became a silent "assume one signer" and autofill carried on
    /// writing a fee the caller never asked for.
    /// </remarks>
    [TestMethod]
    public async Task TestUCalculateFee_LoanSet_CancellationIsNotSwallowedByTheSignerFallback()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            CounterpartySignerLists = CreateSignerList(3)
        };
        var tx = CreateLoanSetTx();

        using CancellationTokenSource cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => client.CalculateFeePerTransactionType(tx, 0, cts.Token));

        Assert.IsFalse(tx.ContainsKey("Fee"), "A cancelled autofill must not leave a fee behind.");
    }

    /// <summary>The same for the Loan lookup, whose fallback is a null object.</summary>
    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_CancellationIsNotSwallowedByTheLoanFallback()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50)
        };
        var tx = CreateLoanPayTx(amount: "10000");

        using CancellationTokenSource cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => client.CalculateFeePerTransactionType(tx, 0, cts.Token));

        Assert.IsFalse(tx.ContainsKey("Fee"), "A cancelled autofill must not leave a fee behind.");
    }

    /// <summary>
    /// The filter must not turn every failure into a hard error: a lookup that fails on its own —
    /// the object is missing — still falls back while the caller's token is untouched.
    /// </summary>
    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_FailedLookupStillFallsBackWhenNotCancelled()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LedgerEntryThrows = true };
        var tx = CreateLoanPayTx(amount: "10000");

        using CancellationTokenSource cts = new CancellationTokenSource();

        await client.CalculateFeePerTransactionType(tx, 0, cts.Token);

        Assert.IsTrue(tx.ContainsKey("Fee"), "An unreadable Loan object is a fallback, not a failure.");
    }

    #endregion

    #region LoanPay Fee Tests

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_FullPaymentFlag_UsesBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 50) };
        var tx = CreateLoanPayTx(amount: "10000");
        tx["Flags"] = (uint)LoanPayFlags.tfLoanFullPayment;

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("12", tx["Fee"]);
        Assert.AreEqual(0, client.LedgerEntryCalls);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_FewPaymentsRemaining_UsesBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 5) };
        var tx = CreateLoanPayTx(amount: "10000");

        await client.CalculateFeePerTransactionType(tx);

        // PaymentRemaining <= kLoanPaymentsPerFeeIncrement: no extra charge
        Assert.AreEqual("12", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_ManyPayments_ChargesPerFiveIncrements()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 50) };
        var tx = CreateLoanPayTx(amount: "1000"); // 1000 / 100 = 10 payments → ceil(10/5) = 2 increments

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("24", tx["Fee"]);
        // A loan created in the last ledger is not in `validated` yet; missing it would underpay.
        Assert.AreEqual(LedgerIndexType.Current, client.LastLedgerEntryRequest?.LedgerIndex?.LedgerIndexType);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_FewPaymentsRemainingWithLargeAmount_StillChargesMaxIncrements()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 6) };
        var tx = CreateLoanPayTx(amount: "1000000");

        await client.CalculateFeePerTransactionType(tx);

        // rippled reads PaymentRemaining only as the <= 5 short-circuit and never clamps the
        // estimate by it, so an amount covering 100 regular payments costs the full 20 increments
        // even with 6 payments left. Clamping here would underpay and hit telINSUF_FEE_P.
        Assert.AreEqual("240", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_PeriodicPaymentNearDecimalLimit_DoesNotOverflow()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50, periodicPayment: "79000000000000000000000000000")
        };
        var tx = CreateLoanPayTx(amount: "1000");

        await client.CalculateFeePerTransactionType(tx);

        // The amount does not even cover one payment: one increment, and no arithmetic overflow.
        Assert.AreEqual("12", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_HugeAmount_CapsAtMaxIncrements()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 500) };
        var tx = CreateLoanPayTx(amount: "1000000"); // 10000 payments, capped at 100/5 = 20 increments

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("240", tx["Fee"]);
    }

    private static Dictionary<string, FeatureInfo> Amendments(params (string Name, bool Enabled)[] features)
    {
        Dictionary<string, FeatureInfo> result = new Dictionary<string, FeatureInfo>();
        for (int i = 0; i < features.Length; i++)
            result[i.ToString("X64")] = new FeatureInfo { Name = features[i].Name, Enabled = features[i].Enabled };
        return result;
    }

    private static readonly DateTime ClosedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>rippled LoanPay.cpp: a loan past NextPaymentDueDate is charged the normal cost.</summary>
    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_LateLoan_UsesBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50, nextPaymentDueDate: ClosedAt.AddSeconds(-10)),
            ClosedLedgerCloseTime = ClosedAt,
        };
        var tx = CreateLoanPayTx(amount: "1000");

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("12", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_LoanNotYetDue_ChargesIncrements()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50, nextPaymentDueDate: ClosedAt.AddSeconds(10)),
            ClosedLedgerCloseTime = ClosedAt,
        };
        var tx = CreateLoanPayTx(amount: "1000"); // 10 payments -> 2 increments

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("24", tx["Fee"]);
    }

    /// <summary>The due instant itself is on time from fixCleanup3_4_0 (exclusive), late before it (inclusive).</summary>
    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_AtDueInstant_FollowsFixCleanup3_4_0()
    {
        var onTime = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50, nextPaymentDueDate: ClosedAt),
            ClosedLedgerCloseTime = ClosedAt,
            FeatureSet = Amendments(("fixCleanup3_1_3", true), ("fixCleanup3_4_0", true)),
        };
        var txOnTime = CreateLoanPayTx(amount: "1000");
        await onTime.CalculateFeePerTransactionType(txOnTime);
        Assert.AreEqual("24", txOnTime["Fee"]);

        var late = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 50, nextPaymentDueDate: ClosedAt),
            ClosedLedgerCloseTime = ClosedAt,
            FeatureSet = Amendments(("fixCleanup3_1_3", true), ("fixCleanup3_4_0", false)),
        };
        var txLate = CreateLoanPayTx(amount: "1000");
        await late.CalculateFeePerTransactionType(txLate);
        Assert.AreEqual("12", txLate["Fee"]);
    }

    /// <summary>rippled LoanPay.cpp caps the increments only when fixCleanup3_1_3 is enabled.</summary>
    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_WithoutFixCleanup3_1_3_IsNotCapped()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 500),
            FeatureSet = Amendments(("fixCleanup3_1_3", false)),
        };
        var tx = CreateLoanPayTx(amount: "1000000"); // 10000 payments / 5 = 2000 increments

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("24000", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_WithFixCleanup3_1_3_IsCapped()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            LoanEntry = CreateLoan(paymentRemaining: 500),
            FeatureSet = Amendments(("fixCleanup3_1_3", true)),
        };
        var tx = CreateLoanPayTx(amount: "1000000");

        await client.CalculateFeePerTransactionType(tx);

        Assert.AreEqual("240", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_LoanNotFound_UsesBaseFee()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LedgerEntryThrows = true };
        var tx = CreateLoanPayTx(amount: "1000");

        await client.CalculateFeePerTransactionType(tx);

        // rippled falls back to the normal cost and lets preclaim reject it
        Assert.AreEqual("12", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_Multisig_MultipliesWholeCost()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC) { LoanEntry = CreateLoan(paymentRemaining: 50) };
        var tx = CreateLoanPayTx(amount: "1000");

        await client.CalculateFeePerTransactionType(tx, signersCount: 1);

        // rippled multiplies the full Transactor cost: (base * (1 + 1)) * 2 increments = 48
        Assert.AreEqual("48", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_LoanPay_IouAmount_RoundsPeriodicPaymentToLoanScale()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC)
        {
            // PeriodicPayment 1.001 rounds up to 1.01 at scale -2, service fee 0.09 → 1.10 per payment
            LoanEntry = CreateLoan(paymentRemaining: 50, periodicPayment: "1.001", loanServiceFee: "0.09", loanScale: -2)
        };
        var tx = CreateLoanPayTx(amount: new Dictionary<string, object>
        {
            ["currency"] = "USD",
            ["issuer"] = "rIssuer",
            ["value"] = "11"
        });

        await client.CalculateFeePerTransactionType(tx);

        // 11 / 1.10 = 10 payments → ceil(10/5) = 2 increments = 24
        Assert.AreEqual("24", tx["Fee"]);
    }

    #endregion

    #region MaxFee Tests

    [TestMethod]
    public async Task TestUCalculateFee_ExceedsMaxFee_CapsAtMax()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC, maxFeeXRP: "0.000050"); // 50 drops max
        var tx = CreatePaymentTx();

        await client.CalculateFeePerTransactionType(tx, signersCount: 10);

        Assert.IsTrue(tx.ContainsKey("Fee"));
        // Would be 12 + (12*10) = 12 + 120 = 132, but capped at 50 (maxFee = 0.000050 XRP)
        Assert.AreEqual("50", tx["Fee"]);
    }

    [TestMethod]
    public async Task TestUCalculateFee_AccountDelete_NotCapped()
    {
        var client = new FeeTestClient(MAINNET_BASE_FEE, RESERVE_INC, maxFeeXRP: "0.000050");
        var tx = new Dictionary<string, object>
        {
            ["TransactionType"] = "AccountDelete",
            ["Account"] = "rTestAccount",
            ["Destination"] = "rDestination"
        };

        await client.CalculateFeePerTransactionType(tx);

        // AccountDelete should NOT be capped
        Assert.AreEqual("2000000", tx["Fee"]);
    }

    #endregion

    #region Helpers

    private static Dictionary<string, object> CreatePaymentTx() => new()
    {
        ["TransactionType"] = "Payment",
        ["Account"] = "rTestAccount",
        ["Destination"] = "rDestination",
        ["Amount"] = "1000000"
    };

    private static Dictionary<string, object> CreateLoanSetTx() => new()
    {
        ["TransactionType"] = "LoanSet",
        ["Account"] = "rTestAccount",
        ["LoanBrokerID"] = "0000000000000000000000000000000000000000000000000000000000000001",
        ["Counterparty"] = "rCounterparty"
    };

    private static Dictionary<string, object> CreateLoanPayTx(object amount) => new()
    {
        ["TransactionType"] = "LoanPay",
        ["Account"] = "rTestAccount",
        ["LoanID"] = "0000000000000000000000000000000000000000000000000000000000000002",
        ["Amount"] = amount
    };

    private static LOLoan CreateLoan(
        uint paymentRemaining,
        string periodicPayment = "100",
        string loanServiceFee = "0",
        int loanScale = 0,
        DateTime? nextPaymentDueDate = null) => new()
        {
            NextPaymentDueDate = nextPaymentDueDate,
            PaymentRemaining = paymentRemaining,
            PeriodicPayment = XrplNumber.Parse(periodicPayment),
            LoanServiceFee = XrplNumber.Parse(loanServiceFee),
            LoanScale = loanScale
        };

    private static LOSignerList[] CreateSignerList(int entries)
    {
        var list = new LOSignerList { SignerEntries = new List<SignerEntryWrapper>() };
        for (int i = 0; i < entries; i++)
        {
            list.SignerEntries.Add(new SignerEntryWrapper
            {
                SignerEntry = new SignerEntry { Account = $"rSigner{i}", SignerWeight = 1 }
            });
        }
        return new[] { list };
    }

    #endregion
}

/// <summary>
/// Minimal mock IXrplClient for fee calculation tests.
/// Implements required methods for CalculateFeePerTransactionType.
/// </summary>
internal class FeeTestClient : IXrplClient
{
    private readonly string _feeXrp;
    private readonly uint _reserveInc;

    public FeeTestClient(string feeXrp, uint reserveInc, string maxFeeXRP = "5")
    {
        _feeXrp = feeXrp;
        _reserveInc = reserveInc;
        this.maxFeeXRP = maxFeeXRP;
        this.feeCushion = 1.0;
    }

    public Connection connection => null!;
    public long DroppedStreamMessages => 0;

    public long StaleSessionFramesDropped => 0;

    // Declared rather than inherited: this substitute returns null from connection, and the
    // interface defaults forward there.
    public long FallbackDispatchedStreamMessages => 0;

    // Declared, never raised: this client answers requests, it does not stream. Being able to
    // declare them at all is the point of the events moving onto IXrplClient - a substitute
    // client could not carry them while they lived only on Connection.
#pragma warning disable CS0067
    public event OnError OnError;
    public event OnWarning OnWarning;
    public event OnServerWarning OnServerWarning;
    public event OnConnected OnConnected;
    public event OnDisconnect OnDisconnect;
    public event OnSessionEnded OnSessionEnded;
    public event OnPing OnPing;
    public event OnLedgerClosed OnLedgerClosed;
    public event OnTransaction OnTransaction;
    public event OnValidationReceived OnValidationReceived;
    public event OnManifestReceived OnManifestReceived;
    public event OnPeerStatusChange OnPeerStatusChange;
    public event OnConsensusPhase OnConsensusPhase;
    public event OnPathFind OnPathFind;
    public event OnBookChanges OnBookChanges;
    public event OnServerStatus OnServerStatus;
    public event Action<ConnectionStatusInfo> OnConnectionStatus;
#pragma warning restore CS0067
    public double feeCushion { get; set; }
    public string maxFeeXRP { get; set; }
    public uint? networkID { get; set; }

    /// <summary>Loan ledger object returned by <see cref="LedgerEntry"/>, if any.</summary>
    public LOLoan? LoanEntry { get; set; }

    /// <summary>Signer lists returned by <see cref="AccountInfo"/>, if any.</summary>
    public LOSignerList[]? CounterpartySignerLists { get; set; }

    /// <summary>When true, <see cref="LedgerEntry"/> fails as it would for a missing object.</summary>
    public bool LedgerEntryThrows { get; set; }

    public int AccountInfoCalls { get; private set; }
    public int LedgerEntryCalls { get; private set; }

    public AccountInfoRequest? LastAccountInfoRequest { get; private set; }
    public LedgerEntryRequest? LastLedgerEntryRequest { get; private set; }

    /// <summary>load_factor reported by <see cref="ServerInfo"/>.</summary>
    public double LoadFactor { get; set; } = 1;

    /// <summary>AccountRoot returned by <see cref="AccountInfo"/> as account_data, if any.</summary>
    public LOAccountRoot? AccountRoot { get; set; }

    public Task<XrplResponse<ServerInfo>> ServerInfo(ServerInfoRequest request, CancellationToken cancellationToken = default)
    {
        var info = new ServerInfo
        {
            Info = new Info()
            {
                LoadFactor = LoadFactor,
                ValidatedLedger = new ValidatedLedger()
                {
                    BaseFeeXrp = decimal.Parse(_feeXrp, System.Globalization.CultureInfo.InvariantCulture)
                }
            }
        };
        return Task.FromResult(new XrplResponse<ServerInfo>(info, default, null, null, null, null, false));
    }

    public Task<XrplResponse<ServerState>> ServerState(ServerStateRequest request, CancellationToken cancellationToken = default)
    {
        var state = new ServerState
        {
            State = new State()
            {
                ValidatedLedger = new StateLedger()
                {
                    ReserveInc = _reserveInc
                }
            }
        };
        return Task.FromResult(new XrplResponse<ServerState>(state, default, null, null, null, null, false));
    }

    /// <summary>Amendments reported by <see cref="ServerFeatures"/>; null makes the call fail.</summary>
    public Dictionary<string, FeatureInfo>? FeatureSet { get; set; }

    /// <summary>Close time of the closed ledger reported by <see cref="Ledger"/>; null makes the call fail.</summary>
    public DateTime? ClosedLedgerCloseTime { get; set; }

    public Task<XrplResponse<ServerFeatures>> ServerFeatures(string feature = null, CancellationToken cancellationToken = default)
    {
        if (FeatureSet is null)
            throw new NotImplementedException();
        return Task.FromResult(new XrplResponse<ServerFeatures>(new ServerFeatures { Features = FeatureSet }, default, null, null, null, null, false));
    }

    public Task<uint> GetLedgerIndex(CancellationToken cancellationToken = default) => Task.FromResult(100u);
    // virtual, so a test that needs a balance can answer one without a second 180-line
    // substitute; this class answers nothing here, as before
    public virtual Task<string> GetXrpBalance(string address, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<Dictionary<string, object>> Autofill(Dictionary<string, object> tx, int? signersCount = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<T> Autofill<T>(T tx, int? signersCount = null, CancellationToken cancellationToken = default) where T : ITransactionRequest => throw new NotSupportedException();

    public Task ChangeServer(string server, XrplClient.ClientOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public string EnsureClassicAddress(string address) => throw new NotSupportedException();

    #region Not Implemented

    public string Url() => throw new NotSupportedException();
    public Task Connect(System.Threading.CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task Disconnect() => throw new NotSupportedException();

    public Task DisconnectAndWaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public bool IsConnected() => throw new NotSupportedException();
    public Task<XrplResponse<object>> Subscribe(SubscribeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<object>> Unsubscribe(UnsubscribeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<object>> Ping(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<Fee>> Fee(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountInfo>> AccountInfo(AccountInfoRequest request, CancellationToken cancellationToken = default)
    {
        // Honour the token the way a real client does, so tests can assert that a caller's
        // cancellation reaches autofill instead of being turned into a fee fallback.
        cancellationToken.ThrowIfCancellationRequested();
        AccountInfoCalls++;
        LastAccountInfoRequest = request;
        AccountInfo info = new AccountInfo { SignerLists = CounterpartySignerLists, AccountData = AccountRoot };
        return Task.FromResult(new XrplResponse<AccountInfo>(info, default, null, null, null, null, false));
    }

    public Task<XrplResponse<AccountOffers>> AccountOffers(AccountOffersRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountCurrencies>> AccountCurrencies(AccountCurrenciesRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountLines>> AccountLines(AccountLinesRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountChannels>> AccountChannels(AccountChannelsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountObjects>> AccountObjects(AccountObjectsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountTransactions>> AccountTransactions(AccountTransactionsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<GatewayBalancesResponse>> GatewayBalances(GatewayBalancesRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<NoRippleCheck>> NoRippleCheck(NoRippleCheckRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<LOLedger>> Ledger(LedgerRequest request, CancellationToken cancellationToken = default)
    {
        if (ClosedLedgerCloseTime is null)
            throw new NotSupportedException();
        LOLedger response = new LOLedger { LedgerEntity = new LedgerEntity { CloseTime = ClosedLedgerCloseTime } };
        return Task.FromResult(new XrplResponse<LOLedger>(response, default, null, null, null, null, false));
    }
    public Task<XrplResponse<LOBaseLedger>> LedgerClosed(LedgerClosedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<LOLedgerCurrentIndex>> LedgerCurrent(LedgerCurrentRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<LOLedgerData>> LedgerData(LedgerDataRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<LedgerEntryResponse>> LedgerEntry(LedgerEntryRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LedgerEntryCalls++;
        LastLedgerEntryRequest = request;
        if (LedgerEntryThrows)
            throw new XrplException("entryNotFound");
        LedgerEntryResponse response = new LedgerEntryResponse { Index = request.Index, Node = LoanEntry };
        return Task.FromResult(new XrplResponse<LedgerEntryResponse>(response, default, null, null, null, null, false));
    }

    public Task<Submit> Submit(Dictionary<string, object> tx, XrplWallet wallet, bool autoFill = true, bool failHard = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<Submit> Submit(ITransactionRequest tx, XrplWallet wallet, bool autoFill = true, bool failHard = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<TransactionResponse>> TxV1(TxRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    // virtual for the same reason GetXrpBalance is: a test that needs a transaction back can
    // answer one without a second 180-line substitute
    public virtual Task<XrplResponse<TransactionSummary>> TxV2(TxRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<BookOffers>> BookOffers(BookOffersRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<DepositAuthorized>> DepositAuthorized(DepositAuthorizedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<NFTBuyOffers>> NFTBuyOffers(NFTBuyOffersRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<NFTSellOffers>> NFTSellOffers(NFTSellOffersRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<NFTInfo>> NFTInfo(NFTInfoRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<NFTHistory>> NFTHistory(NFTHistoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AccountNFTs>> AccountNFTs(AccountNFTsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<AMMInfoResponse>> AmmInfo(AMMInfoRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<object>> Random(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<object>> AnyRequest(BaseRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<Dictionary<string, object>>> Request(Dictionary<string, object> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<T>> GRequest<T, R>(R request, CancellationToken cancellationToken = default) where R : BaseRequest => throw new NotSupportedException();
    public Task<XrplResponse<SimulateResponse>> Simulate(SimulateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<PathFindResponse>> PathFind(PathFindCreateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<PathFindResponse>> PathFindClose(PathFindCloseRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<PathFindResponse>> PathFindStatus(PathFindStatusRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<RipplePathFindResponse>> RipplePathFind(RipplePathFindRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<ChannelAuthorizeResponse>> ChannelAuthorize(ChannelAuthorizeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<ChannelVerifyResponse>> ChannelVerify(ChannelVerifyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<ServerDefinitionsResponse>> ServerDefinitions(ServerDefinitionsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<VaultInfoResponse>> VaultInfo(VaultInfoRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<XrplResponse<TransactionEntryResponse>> TransactionEntry(TransactionEntryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public void Dispose() { }

    #endregion
}
