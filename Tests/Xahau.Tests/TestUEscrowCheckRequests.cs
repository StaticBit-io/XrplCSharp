using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>The classes for escrows and checks, and the condition of an escrow.</summary>
    [TestClass]
    public class TestUEscrowCheckRequests
    {
        private const string One = WalletTransactions.One;
        private const string Hash = WalletTransactions.Hash;

        // PreimageSha256_test.cpp:54-61 of the node: the pair for no bytes, and the pair for "aaa".
        private const string EmptyCondition =
            "A0258020E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855810100";
        private const string EmptyFulfillment = "A0028000";
        private const string Condition =
            "A02580209834876DCFB05CB167A5C24953EBA58C4AC89B1ADF57F28F2F9D09AF107EE8F0810103";
        private const string Fulfillment = "A0058003616161";

        private const string Fingerprint = "9834876DCFB05CB167A5C24953EBA58C4AC89B1ADF57F28F2F9D09AF107EE8F0";

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly string Sender = Key.DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new EscrowCreate
            {
                Account = Sender,
                Destination = One,
                Amount = XahauAmount.Native(1_000_000),
                Condition = Condition,
                FinishAfter = 800,
                CancelAfter = 900,
                DestinationTag = 0,
            },
            new EscrowCreate { Account = Sender, Destination = Sender, Amount = Usd("2"), FinishAfter = 800 },
            new EscrowFinish
            {
                Account = Sender,
                Owner = One,
                OfferSequence = 5,
                Condition = Condition,
                Fulfillment = Fulfillment,
            },
            new EscrowFinish { Account = Sender, Owner = One, EscrowId = Hash },
            new EscrowCancel { Account = Sender, Owner = One, OfferSequence = 0 },
            new EscrowCancel { Account = Sender, Owner = One, EscrowId = Hash },
            new CheckCreate
            {
                Account = Sender,
                Destination = One,
                SendMax = Usd("10"),
                Expiration = 900,
                DestinationTag = 7,
                InvoiceId = Hash,
            },
            new CheckCash { Account = Sender, CheckId = Hash, Amount = XahauAmount.Native(5) },
            new CheckCash { Account = Sender, CheckId = Hash, DeliverMin = Usd("1") },
            new CheckCancel { Account = Sender, CheckId = Hash },
        ];

        private static XahauAmount Usd(string value) => XahauAmount.Issued("USD", One, value);

        private static EscrowCreate Escrow(string condition) => new()
        {
            Account = Sender,
            Destination = One,
            Amount = XahauAmount.Native(5),
            Condition = condition,
            CancelAfter = 900,
        };

        private static EscrowFinish Finish(string condition, string fulfillment)
            => new() { Account = Sender, Owner = One, OfferSequence = 5, Condition = condition, Fulfillment = fulfillment };

        [TestMethod]
        public void TestUPreimageCondition_IsTheOneOfTheNode()
        {
            PreimageCondition pair = PreimageCondition.FromPreimage("aaa"u8);
            Assert.AreEqual(Condition, pair.Condition);
            Assert.AreEqual(Fulfillment, pair.Fulfillment);
            Assert.AreEqual(Condition, pair.ToString(), "The fulfillment is a secret.");
        }

        /// <summary>The lengths that DER writes in another way: 128 as a number and as a length.</summary>
        [TestMethod]
        [DataRow(1, "810101", "A0038001")]
        [DataRow(125, "81017D", "A07F807D")]
        [DataRow(126, "81017E", "A08180807E")]
        [DataRow(127, "81017F", "A08181807F")]
        [DataRow(128, "81020080", "A08183808180")]
        public void TestUPreimageCondition_IsWrittenInDerForEveryLength(int length, string cost, string start)
        {
            PreimageCondition pair = PreimageCondition.FromPreimage(new byte[length]);

            StringAssert.EndsWith(pair.Condition, cost);
            StringAssert.StartsWith(pair.Fulfillment, start);
            XahauWallet.Check(Finish(pair.Condition, pair.Fulfillment), XahauNetwork.Mainnet);
        }

        [TestMethod]
        public void TestUPreimageCondition_TakesNoLongerAndNoEmptyPreimage()
        {
            Assert.ThrowsExactly<ArgumentException>(
                () => PreimageCondition.FromPreimage(new byte[PreimageCondition.MaxPreimageBytes + 1]));
            Assert.ThrowsExactly<ArgumentException>(() => PreimageCondition.FromPreimage([]));
        }

        /// <summary>The helper makes no empty pair, and a transaction that has the one of the node is taken.</summary>
        [TestMethod]
        public void TestUCondition_OfNoBytesFromTheNodeIsTaken()
        {
            XahauWallet.Check(Escrow(EmptyCondition), XahauNetwork.Mainnet);
            XahauWallet.Check(Finish(EmptyCondition, EmptyFulfillment), XahauNetwork.Mainnet);
        }

        /// <summary>Each is refused by the decoder of the node, <c>Condition.cpp</c> and <c>utils.h</c>.</summary>
        [TestMethod]
        [DataRow("", "nothing")]
        [DataRow("A0", "one byte")]
        [DataRow("A0258020", "cut off")]
        [DataRow("80258020" + Fingerprint + "810103", "not constructed")]
        [DataRow("A1258020" + Fingerprint + "810103", "another type")]
        [DataRow("BF258020" + Fingerprint + "810103", "a long tag")]
        [DataRow("A0268020" + Fingerprint + "810103", "a length beyond the end")]
        [DataRow("A0258020" + Fingerprint + "81010300", "a byte after it")]
        [DataRow("A0268020" + Fingerprint + "81010300", "a byte inside after the cost")]
        [DataRow("A024801F9834876DCFB05CB167A5C24953EBA58C4AC89B1ADF57F28F2F9D09AF107EE8810103", "a hash of 31 bytes")]
        [DataRow("A0258120" + Fingerprint + "810103", "another tag for the hash")]
        [DataRow("A0258020" + Fingerprint + "820103", "another tag for the cost")]
        [DataRow("A0248020" + Fingerprint + "8100", "an empty cost")]
        [DataRow("A0258020" + Fingerprint + "810180", "a negative cost")]
        [DataRow("A0268020" + Fingerprint + "81020081", "a cost of 129")]
        [DataRow("A02A8020" + Fingerprint + "8106000000000001", "a cost of 6 bytes")]
        [DataRow("A08000", "a length of no bytes")]
        public void TestUCondition_ThatTheNodeCannotReadIsRefused(string condition, string what)
        {
            AssertRefused(Escrow(condition), XahauRefusalReason.Rule, "Condition", what);
            AssertRefused(Finish(condition, Fulfillment), XahauRefusalReason.Rule, "Condition", what);
        }

        /// <summary>The node takes lengths and numbers that are written longer than needed, so the wallet does too.</summary>
        [TestMethod]
        [DataRow("A081258020" + Fingerprint + "810103")]
        [DataRow("A0268020" + Fingerprint + "81020003")]
        public void TestUCondition_WrittenLongerThanNeededIsTaken(string condition)
        {
            XahauWallet.Check(Escrow(condition), XahauNetwork.Mainnet);
            XahauWallet.Check(Finish(condition, Fulfillment), XahauNetwork.Mainnet);
        }

        /// <summary>
        /// The node takes it: there is one preimage of no bytes, so a condition of the cost 0 with another hash can never be
        /// fulfilled.
        /// </summary>
        [TestMethod]
        public void TestUCondition_ThatNothingCanFulfilIsRefused()
        {
            AssertRefused(Escrow("A0258020" + Fingerprint + "810100"), XahauRefusalReason.Rule, "Condition");
        }

        [TestMethod]
        [DataRow("", "nothing")]
        [DataRow("A005800361", "cut off")]
        [DataRow("A005800361616100", "a byte after it")]
        [DataRow("A006800361616100", "a byte inside after the preimage")]
        [DataRow("A1058003616161", "another type")]
        [DataRow("A0058103616161", "another tag")]
        [DataRow("A0058003616162", "another preimage")]
        [DataRow(EmptyFulfillment, "a preimage of another length")]
        public void TestUFulfillment_ThatDoesNotFitIsRefused(string fulfillment, string what)
            => AssertRefused(Finish(Condition, fulfillment), XahauRefusalReason.Rule, "Fulfillment", what);

        /// <summary>The check is made where all inputs meet, not in the classes.</summary>
        [TestMethod]
        public void TestUCondition_IsCheckedForJsonAndDictionariesToo()
        {
            JsonObject json = Escrow("A0258020").ToJson();

            Assert.AreEqual(
                "Condition",
                Assert.ThrowsExactly<XahauTransactionException>(() => XahauWallet.Check(json, XahauNetwork.Mainnet)).Path);
            Assert.AreEqual(
                "Condition",
                Assert.ThrowsExactly<XahauTransactionException>(
                    () => XahauWallet.Check(WalletTransactions.Dictionary(json), XahauNetwork.Mainnet)).Path);
        }

        /// <summary>One mistake for each type: the classes let it pass, and the rules of the wallet find it.</summary>
        [TestMethod]
        public void TestUMistakes_AreFoundByTheRulesOfTheWallet()
        {
            EscrowCreate escrow = Escrow(Condition);
            AssertRefused(escrow with { Condition = null, CancelAfter = null }, XahauRefusalReason.Rule, "CancelAfter");
            AssertRefused(escrow with { Condition = null }, XahauRefusalReason.Rule, "FinishAfter");
            AssertRefused(escrow with { FinishAfter = 900 }, XahauRefusalReason.Rule, "CancelAfter");
            AssertRefused(escrow with { Amount = XahauAmount.Native(0) }, XahauRefusalReason.Rule, "Amount");
            AssertRefused(
                new EscrowFinish { Account = Sender, Owner = One }, XahauRefusalReason.Rule, "EscrowID");
            AssertRefused(
                new EscrowFinish { Account = Sender, Owner = One, OfferSequence = 1, EscrowId = Hash },
                XahauRefusalReason.Rule,
                "EscrowID");
            AssertRefused(Finish(Condition, Fulfillment) with { Fulfillment = null }, XahauRefusalReason.Rule, "Condition");
            AssertRefused(new EscrowCancel { Account = Sender, Owner = One }, XahauRefusalReason.Rule, "EscrowID");
            AssertRefused(
                new CheckCreate { Account = Sender, Destination = Sender, SendMax = Usd("1") },
                XahauRefusalReason.Rule,
                "Destination");
            AssertRefused(
                new CheckCreate { Account = Sender, Destination = One, SendMax = Usd("1"), Expiration = 0 },
                XahauRefusalReason.Rule,
                "Expiration");
            AssertRefused(new CheckCash { Account = Sender, CheckId = Hash }, XahauRefusalReason.Rule, "Amount");
            AssertRefused(
                new CheckCash { Account = Sender, CheckId = Hash, Amount = Usd("1"), DeliverMin = Usd("1") },
                XahauRefusalReason.Rule,
                "Amount");
            AssertRefused(new CheckCancel { Account = Sender, CheckId = null! }, XahauRefusalReason.Field, "CheckID");
        }

        private static void AssertRefused(
            XahauTransaction transaction, XahauRefusalReason reason, string path, string? what = null)
        {
            XahauTransactionException found = Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Check(transaction, XahauNetwork.Mainnet), what ?? string.Empty);
            Assert.AreEqual(path, found.Path, $"{what} {found.Message}");
            Assert.AreEqual(reason, found.Reason, $"{what} {found.Message}");
        }
    }
}
