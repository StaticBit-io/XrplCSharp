using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.Client.Json;
using Xrpl.Models;
using Xrpl.Models.Transactions;
using Xrpl.Models.Utils;
using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests
{
    /// <summary>
    /// Batch × co-signing interplay (#43/#47): required batch signers now
    /// include the inner initiator (Delegate-aware), the inner Counterparty
    /// and the inner Sponsor carrying a SponsorSignature marker — mirroring
    /// rippled Batch::preflight requiredSigners; plus the outer-batch sponsor
    /// routing and the new client-side validation rules.
    /// </summary>
    [TestClass]
    public class TestUBatchCoSigning
    {
        private const string SubmitterSeed = "sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP";
        private const string SponsorSeed = "sEdTTqBarUA64vciRMqd1KwpBguQuXJ";
        private const string DestinationSeed = "sEdVPTJ6emfG3hCFdubKMpaskvkWLrT";
        private const string OtherSeed = "sEdVUGxDJ7sqTupycsVNowrQMeJn7UP";
        private const string CounterpartySeed = "sEdVYaN7HpU9U7S17zkzPW7pCKqWXzR";

        private static XrplWallet Root => XrplWallet.FromSeed(SubmitterSeed);
        private static XrplWallet Sponsor => XrplWallet.FromSeed(SponsorSeed);
        private static XrplWallet Destination => XrplWallet.FromSeed(DestinationSeed);
        private static XrplWallet Other => XrplWallet.FromSeed(OtherSeed);
        private static XrplWallet Counterparty => XrplWallet.FromSeed(CounterpartySeed);

        private static Dictionary<string, object> ToDict(JsonObject json) =>
            JsonSerializer.Deserialize<Dictionary<string, object>>(json.ToJsonString(), XrplJsonOptions.Default);

        private static JsonObject InnerPayment(string account, JsonObject? extra = null)
        {
            JsonObject inner = new JsonObject
            {
                ["TransactionType"] = "Payment",
                ["Flags"] = 0x40000000u, // tfInnerBatchTxn
                ["Account"] = account,
                ["Destination"] = Destination.ClassicAddress,
                ["Amount"] = "1000000",
                ["Fee"] = "0",
                ["Sequence"] = 0u,
                ["SigningPubKey"] = "",
            };
            if (extra is not null)
            {
                foreach (var kv in extra)
                    inner[kv.Key] = kv.Value?.DeepClone();
            }
            return new JsonObject { ["RawTransaction"] = inner };
        }

        private static JsonObject OuterBatch(params JsonObject[] inners)
        {
            JsonArray raw = new JsonArray();
            foreach (JsonObject inner in inners)
                raw.Add(inner.DeepClone());
            return new JsonObject
            {
                ["TransactionType"] = "Batch",
                ["Account"] = Root.ClassicAddress,
                ["Flags"] = 0x00010000u, // tfAllOrNothing
                ["Fee"] = "100",
                ["Sequence"] = 5u,
                ["LastLedgerSequence"] = 8000010u,
                ["RawTransactions"] = raw,
                ["SigningPubKey"] = Root.PublicKey,
            };
        }

        [TestMethod]
        public void TestURequiredSigners_CollectDelegateCounterpartySponsorMarker()
        {
            JsonObject batch = OuterBatch(
                // delegated inner: the Delegate is the required signer, not the Account
                InnerPayment(Destination.ClassicAddress, new JsonObject { ["Delegate"] = Other.ClassicAddress }),
                // LoanSet-style inner: the Counterparty is required too
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Counterparty"] = Counterparty.ClassicAddress }),
                // sponsored inner WITH the marker: the sponsor is required
                InnerPayment(Root.ClassicAddress, new JsonObject
                {
                    ["Sponsor"] = Sponsor.ClassicAddress,
                    ["SponsorFlags"] = 2u,
                    ["SponsorSignature"] = new JsonObject(),
                    ["Amount"] = "2000000",
                }));

            var accounts = ToDict(batch).GetBatchSignerAccounts();

            CollectionAssert.Contains(accounts.Raw, Other.ClassicAddress, "the Delegate must be required");
            CollectionAssert.DoesNotContain(accounts.Raw, Destination.ClassicAddress, "a delegated inner's Account is not the initiator");
            CollectionAssert.Contains(accounts.Raw, Counterparty.ClassicAddress, "the inner Counterparty must be required");
            CollectionAssert.Contains(accounts.Raw, Sponsor.ClassicAddress, "the Sponsor with a marker must be required");
        }

        [TestMethod]
        public void TestURequiredSigners_SponsorWithoutMarkerIsNotRequired()
        {
            JsonObject batch = OuterBatch(
                InnerPayment(Other.ClassicAddress, new JsonObject
                {
                    ["Sponsor"] = Sponsor.ClassicAddress,
                    ["SponsorFlags"] = 2u,
                    // no SponsorSignature marker: relationship without require-sign
                }));

            var accounts = ToDict(batch).GetBatchSignerAccounts();

            CollectionAssert.Contains(accounts.Raw, Other.ClassicAddress);
            CollectionAssert.DoesNotContain(accounts.Raw, Sponsor.ClassicAddress,
                "without the SponsorSignature marker the sponsor is not a required batch signer");
        }

        [TestMethod]
        public void TestUSign_OuterBatchSponsor_RoutesToSponsorSignature()
        {
            JsonObject batch = OuterBatch(
                InnerPayment(Other.ClassicAddress),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" }));
            batch["Sponsor"] = Sponsor.ClassicAddress;
            batch["SponsorFlags"] = 1u; // spfSponsorFee

            var viaUnified = Sponsor.Sign(ToDict(batch));
            var viaExplicit = Sponsor.SignAsSponsor(ToDict(batch));
            Assert.AreEqual(viaExplicit.TxBlob, viaUnified.TxBlob);

            JsonObject decoded = XrplBinaryCodec.Decode(viaUnified.TxBlob).AsObject();
            Assert.IsNotNull(decoded["SponsorSignature"]);
            Assert.IsNull(decoded["TxnSignature"]);
        }

        [TestMethod]
        public void TestUValidateBatch_SingleInner_Throws()
        {
            // rippled Batch::preflight answers temARRAY_EMPTY to fewer than two inners
            Dictionary<string, object> batch = ToDict(OuterBatch(InnerPayment(Other.ClassicAddress)));

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "at least 2");
        }

        [TestMethod]
        [DataRow(24, false)]
        [DataRow(25, true)]
        public void TestUValidateBatch_BatchSignersCount_CappedAt24(int count, bool throws)
        {
            // rippled Batch::preflight: more than kMaxBatchSigners (8 * 3) is temARRAY_TOO_LARGE
            JsonObject outer = OuterBatch(
                InnerPayment(Other.ClassicAddress),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" }));
            JsonArray batchSigners = new JsonArray();
            for (int i = 0; i < count; i++)
                batchSigners.Add(new JsonObject { ["BatchSigner"] = new JsonObject { ["Account"] = XrplWallet.Generate().ClassicAddress } });
            outer["BatchSigners"] = batchSigners;
            Dictionary<string, object> batch = ToDict(outer);

            if (!throws)
            {
                Validation.ValidateBatch(batch);
                return;
            }

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "temARRAY_TOO_LARGE");
        }

        [TestMethod]
        public void TestUValidateBatch_OuterReserveSponsorship_Throws()
        {
            Dictionary<string, object> batch = ToDict(OuterBatch(
                InnerPayment(Other.ClassicAddress),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" })));
            batch["Sponsor"] = Sponsor.ClassicAddress;
            batch["SponsorFlags"] = 2u; // spfSponsorReserve — forbidden on outer

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "spfSponsorReserve");
        }

        [TestMethod]
        public void TestUValidateBatch_InnerFeeSponsorship_Throws()
        {
            Dictionary<string, object> batch = ToDict(OuterBatch(
                InnerPayment(Other.ClassicAddress, new JsonObject
                {
                    ["Sponsor"] = Sponsor.ClassicAddress,
                    ["SponsorFlags"] = 1u, // spfSponsorFee — forbidden on inner
                }),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" })));

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "spfSponsorFee");
        }

        [TestMethod]
        public void TestUValidateBatch_MarkerNotAnObject_Throws()
        {
            // a scalar marker can never serialize as an STObject — reject it
            // client-side instead of failing deep inside the binary codec
            Dictionary<string, object> batch = ToDict(OuterBatch(
                InnerPayment(Other.ClassicAddress, new JsonObject
                {
                    ["Sponsor"] = Sponsor.ClassicAddress,
                    ["SponsorFlags"] = 2u,
                    ["SponsorSignature"] = "DEADBEEF",
                }),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" })));

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "must be an object");
        }

        [TestMethod]
        [DataRow("VaultCreate")]
        [DataRow("VaultSet")]
        [DataRow("VaultDelete")]
        [DataRow("VaultDeposit")]
        [DataRow("VaultWithdraw")]
        [DataRow("VaultClawback")]
        [DataRow("LoanBrokerSet")]
        [DataRow("LoanBrokerDelete")]
        [DataRow("LoanBrokerCoverDeposit")]
        [DataRow("LoanBrokerCoverWithdraw")]
        [DataRow("LoanBrokerCoverClawback")]
        [DataRow("LoanSet")]
        [DataRow("LoanDelete")]
        [DataRow("LoanManage")]
        [DataRow("LoanPay")]
        public void TestUValidateBatch_LendingInner_LeftToTheNode(string innerType)
        {
            // rippled Batch::preflight rejects these types (kDisabledTxTypes →
            // temINVALID_INNER_BATCH) only while LendingProtocolV1_2 is not
            // enabled; the offline check has no ledger rules, so it lets them through
            JsonObject lendingInner = InnerPayment(Root.ClassicAddress, new JsonObject
            {
                ["Counterparty"] = Counterparty.ClassicAddress,
            });
            lendingInner["RawTransaction"]["TransactionType"] = innerType;

            Dictionary<string, object> batch = ToDict(OuterBatch(
                lendingInner,
                InnerPayment(Other.ClassicAddress)));

            Validation.ValidateBatch(batch);
        }

        [TestMethod]
        public void TestUBuildBatch_TypedLoanSetAndVaultDeposit_Builds()
        {
            Batch batch = BatchUtils.Build(Root.ClassicAddress, new ITransactionRequest[]
            {
                new LoanSet
                {
                    Account = Root.ClassicAddress,
                    LoanBrokerID = "DB303FC1C7611B22C09E773B51044F6BEA02EF917DF59A2E2860871E167066A5",
                    Counterparty = Counterparty.ClassicAddress,
                    PrincipalRequested = 10000000,
                },
                new VaultDeposit
                {
                    Account = Other.ClassicAddress,
                    VaultID = "9C8342F8DDA1D8B3B4D2F1E0D5A6C7B8E9F0A1B2C3D4E5F60718293A4B5C6D7E",
                    Amount = new Xrpl.Models.Common.Currency { ValueAsXrp = 1m },
                },
            }, BatchFlags.tfAllOrNothing);

            Assert.AreEqual(2, batch.RawTransactions.Count);
            Assert.AreEqual(TransactionType.LoanSet, batch.RawTransactions[0].RawTransaction.TransactionType);
            Assert.AreEqual(TransactionType.VaultDeposit, batch.RawTransactions[1].RawTransaction.TransactionType);
        }

        [TestMethod]
        public void TestUValidateBatch_MarkerWithSignatureMaterial_Throws()
        {
            Dictionary<string, object> batch = ToDict(OuterBatch(
                InnerPayment(Other.ClassicAddress, new JsonObject
                {
                    ["Sponsor"] = Sponsor.ClassicAddress,
                    ["SponsorFlags"] = 2u,
                    ["SponsorSignature"] = new JsonObject
                    {
                        ["SigningPubKey"] = Sponsor.PublicKey,
                        ["TxnSignature"] = "DEADBEEF",
                    },
                }),
                InnerPayment(Root.ClassicAddress, new JsonObject { ["Amount"] = "3000000" })));

            var ex = Assert.ThrowsExactly<System.ArgumentException>(() => Validation.ValidateBatch(batch));
            StringAssert.Contains(ex.Message, "SponsorSignature");
        }
    }
}
