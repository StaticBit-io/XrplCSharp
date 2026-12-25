using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>The classes for payments and account settings. What holds for every class is in <see cref="TestURequestClasses"/>.</summary>
    [TestClass]
    public class TestUPaymentRequests
    {
        private const string One = WalletTransactions.One;
        private const string Two = WalletTransactions.Two;
        private const string Hash = WalletTransactions.Hash;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);
        private static readonly string Sender = Key.DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new Payment { Account = Sender, Destination = One, Amount = XahauAmount.Native(1_000_000) },
            new Payment
            {
                Account = Sender,
                Destination = One,
                Amount = Usd("1.5"),
                SendMax = XahauAmount.Native(100),
                Paths = [[XahauPathStep.Create(Two, null, null), XahauPathStep.Create(null, "USD", One)], [XahauPathStep.Create(null, "XAH", null)]],
                DeliverMin = Usd("0.5"),
                DestinationTag = 0,
                InvoiceId = Hash,
                TypeFlags = PaymentFlags.tfPartialPayment | PaymentFlags.tfLimitQuality,
            },
            new TrustSet
            {
                Account = Sender,
                LimitAmount = Usd("100"),
                QualityIn = 0,
                QualityOut = 1_000_000_000,
                TypeFlags = TrustSetFlags.tfSetNoRipple,
            },
            new AccountSet
            {
                Account = Sender,
                SetFlag = AccountSetAsfFlag.asfTshCollect,
                ClearFlag = AccountSetAsfFlag.asfDisallowXRP,
                TransferRate = 1_005_000_000,
                TickSize = 5,
                Domain = "6578616D706C652E636F6D",
                EmailHash = "98B4375E4D753221D2C6E8AAB7BD3F24",
                MessageKey = WalletTransactions.Key,
                WalletLocator = Hash,
                HookStateScale = 4,
                AppLoader = "3C68746D6C3E3C2F68746D6C3E",
                TypeFlags = AccountSetFlags.tfRequireDestTag,
            },
            new AccountSet { Account = Sender, Domain = "", MessageKey = "", AppLoader = "", TransferRate = 0, TickSize = 0 },
            new SetRegularKey { Account = Sender, RegularKey = One },
            new SetRegularKey { Account = Sender, RegularKey = null },
            new SignerListSet
            {
                Account = Sender,
                SignerQuorum = 3,
                SignerEntries =
                [
                    new SignerEntry { Account = One, SignerWeight = 2 },
                    new SignerEntry { Account = Two, SignerWeight = 1, WalletLocator = Hash },
                ],
            },
            new SignerListSet { Account = Sender, SignerQuorum = 0 },
            new DepositPreauth { Account = Sender, Authorize = One },
            new DepositPreauth { Account = Sender, Unauthorize = One },
            new Clawback { Account = Sender, Amount = Usd("5") },
        ];

        private static XahauAmount Usd(string value) => XahauAmount.Issued("USD", One, value);

        private static Payment Drops(string destination)
            => new() { Account = Sender, Destination = destination, Amount = XahauAmount.Native(5) };

        private static XahauTransactionResponse Signed(XahauTransaction transaction)
        {
            XahauSignature signature = Wallet.Sign(transaction with { NetworkId = 21337, Sequence = 7, Fee = XahauAmount.Native(12) });
            return JsonSerializer.Deserialize<XahauTransactionResponse>(
                new JsonObject { ["tx_blob"] = signature.Blob }.ToJsonString(), XahauJsonOptions.Default)!;
        }

        [TestMethod]
        public void TestUPayment_HasTheJsonOfTheNode()
        {
            Payment payment = new()
            {
                Account = Sender,
                Destination = One,
                Amount = Usd("1.50"),
                TypeFlags = PaymentFlags.tfPartialPayment,
                Memos = [new Memo { MemoData = "AB" }],
                Paths = [[XahauPathStep.Create(Two, null, null)]],
            };

            Assert.IsTrue(
                JsonNode.DeepEquals(
                    JsonNode.Parse($$$"""
                        {"TransactionType":"Payment","Account":"{{{Sender}}}","Destination":"{{{One}}}",
                         "Amount":{"currency":"USD","issuer":"{{{One}}}","value":"1.50"},"Flags":131072,
                         "Memos":[{"Memo":{"MemoData":"AB"}}],"Paths":[[{"account":"{{{Two}}}"}]]}
                        """),
                    payment.ToJson()),
                payment.ToString());
        }

        [TestMethod]
        public void TestUWith_KeepsTheClassAndTheRest()
        {
            Payment payment = Drops(One) with { DestinationTag = 7 };
            Payment changed = payment with { TypeFlags = PaymentFlags.tfNoRippleDirect, SourceTag = 3 };

            Assert.AreEqual(65536u, changed.Flags);
            Assert.AreEqual(7u, changed.DestinationTag);
            Assert.IsNull(payment.Flags);
            Assert.IsNull(payment.SourceTag);
            Assert.AreEqual(payment, changed with { Flags = null, SourceTag = null });
        }

        [TestMethod]
        public void TestUXAddresses_BecomeClassicAndGiveTheirTags()
        {
            string sender = XrplAddressCodec.ClassicAddressToXAddress(Sender, 3, isTest: false);
            string receiver = XrplAddressCodec.ClassicAddressToXAddress(One, 9, isTest: false);
            Payment payment = Drops(receiver) with { Account = sender };

            PaymentResponse read = (PaymentResponse)Signed(payment);

            Assert.AreEqual(sender, payment.Account, "The object keeps what it was given.");
            Assert.AreEqual(receiver, payment.Destination);
            Assert.AreEqual(Sender, read.Account);
            Assert.AreEqual(3u, read.SourceTag);
            Assert.AreEqual(One, read.Destination);
            Assert.AreEqual(9u, read.DestinationTag);
        }

        [TestMethod]
        public void TestUXAddresses_ThatDoNotFitAreRefused()
        {
            string tagged = XrplAddressCodec.ClassicAddressToXAddress(One, 9, isTest: false);
            string test = XrplAddressCodec.ClassicAddressToXAddress(One, 9, isTest: true);

            AssertRefused(Drops(tagged) with { DestinationTag = 8 }, XahauRefusalReason.Rule, "DestinationTag");
            AssertRefused(Drops(test), XahauRefusalReason.OtherNetwork, "Destination");
            // Neither has a field for the tag.
            AssertRefused(new SetRegularKey { Account = Sender, RegularKey = tagged }, XahauRefusalReason.Value, "RegularKey");
            AssertRefused(new DepositPreauth { Account = Sender, Authorize = tagged }, XahauRefusalReason.Value, "Authorize");
        }

        /// <summary>One mistake for each type: the classes let it pass, and the rules of the wallet find it.</summary>
        [TestMethod]
        public void TestUMistakes_AreFoundByTheRulesOfTheWallet()
        {
            AssertRefused(Drops(One) with { DeliverMin = XahauAmount.Native(1) }, XahauRefusalReason.Rule, "DeliverMin");
            AssertRefused(Drops(One) with { Destination = null! }, XahauRefusalReason.Field, "Destination");
            AssertRefused(Drops(One) with { Paths = [] }, XahauRefusalReason.Field, "Paths");
            AssertRefused(Drops(One) with { Memos = [null!] }, XahauRefusalReason.Value, "Memos[0].Memo");
            AssertRefused(
                new TrustSet { Account = Sender, LimitAmount = XahauAmount.Native(5) }, XahauRefusalReason.Rule, "LimitAmount");
            AssertRefused(new AccountSet { Account = Sender, TickSize = 2 }, XahauRefusalReason.Rule, "TickSize");
            AssertRefused(
                new AccountSet
                {
                    Account = Sender,
                    SetFlag = AccountSetAsfFlag.asfRequireAuth,
                    TypeFlags = AccountSetFlags.tfOptionalAuth,
                },
                XahauRefusalReason.Rule,
                "Flags");
            AssertRefused(new SetRegularKey { Account = Sender, RegularKey = Sender }, XahauRefusalReason.Rule, "RegularKey");
            AssertRefused(new SignerListSet { Account = Sender, SignerQuorum = 1 }, XahauRefusalReason.Rule, "SignerEntries");
            AssertRefused(
                new SignerListSet { Account = Sender, SignerQuorum = 1, SignerEntries = [new SignerEntry { Account = One }] },
                XahauRefusalReason.Field,
                "SignerEntries[0].SignerEntry.SignerWeight");
            AssertRefused(
                new DepositPreauth { Account = Sender, Authorize = One, Unauthorize = Two }, XahauRefusalReason.Rule, "Authorize");
            AssertRefused(new TicketCreate { Account = Sender, TicketCount = 0 }, XahauRefusalReason.Rule, "TicketCount");
            AssertRefused(
                new Clawback { Account = Sender, Amount = XahauAmount.Issued("USD", Sender, "5") },
                XahauRefusalReason.Rule,
                "Amount.issuer");
        }

        [TestMethod]
        public void TestUCheck_LooksAtTheFieldsThatAutofillWouldLeave()
        {
            AssertRefused(Drops(One) with { NetworkId = 21338 }, XahauRefusalReason.OtherNetwork, "NetworkID");
            AssertRefused(Drops(One) with { TicketSequence = 5, Sequence = 6 }, XahauRefusalReason.Rule, "Sequence");
            AssertRefused(Drops(One) with { Fee = Usd("1") }, XahauRefusalReason.Rule, "Fee");
            XahauWallet.Check(Drops(One) with { NetworkId = 21338 }, XahauNetwork.Testnet);
        }

        [TestMethod]
        public void TestUCheck_TakesAKeyAndRefusesASignature()
        {
            JsonObject payment = Drops(One).ToJson();
            payment["SigningPubKey"] = Key.PublicKey;
            string before = payment.ToJsonString();
            XahauWallet.Check(payment, XahauNetwork.Mainnet);
            Assert.AreEqual(before, payment.ToJsonString(), "The object of the caller was changed.");

            payment["SigningPubKey"] = "AB";
            Assert.AreEqual("SigningPubKey", Refusal(() => XahauWallet.Check(payment, XahauNetwork.Mainnet)).Path);
            payment.Remove("SigningPubKey");
            payment["TxnSignature"] = "AB";
            Assert.AreEqual(
                XahauRefusalReason.AlreadySigned, Refusal(() => XahauWallet.Check(payment, XahauNetwork.Mainnet)).Reason);
        }

        [TestMethod]
        public void TestUTexts_BecomeHexAndBack()
        {
            AccountSet account = new() { Account = Sender, DomainText = "example.com" };
            Assert.AreEqual("6578616D706C652E636F6D", account.Domain);
            Assert.AreEqual("example.com", account.DomainText);
            Assert.AreEqual("", (account with { DomainText = "" }).Domain, "An empty one removes the domain.");
            Assert.IsNull((account with { DomainText = null }).Domain);
            Assert.IsNull((account with { Domain = "FF" }).DomainText);

            Memo memo = Memo.FromText("\u00E9", type: "a/b");
            Assert.AreEqual("C3A9", memo.MemoData);
            Assert.AreEqual("612F62", memo.MemoType);
            Assert.IsNull(memo.MemoFormat);
            Assert.AreEqual("\u00E9", memo.DataText);
            XahauWallet.Check(Drops(One) with { Memos = [memo] }, XahauNetwork.Mainnet);

            Assert.Throws<ArgumentException>(() => Memo.FromText("\uD800"));
            Assert.Throws<ArgumentException>(() => account with { DomainText = "\uD800" });
            Assert.ThrowsExactly<ArgumentNullException>(() => Memo.FromText(null!));
        }

        [TestMethod]
        public void TestUCheck_NeedsBothArguments()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.Check((IXahauTransaction)null!, XahauNetwork.Mainnet));
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauWallet.Check(Drops(One), null!));
        }

        /// <summary>The check without a key and the wallet say the same.</summary>
        private static void AssertRefused(XahauTransaction transaction, XahauRefusalReason reason, string path)
        {
            XahauTransactionException found = Refusal(() => XahauWallet.Check(transaction, XahauNetwork.Mainnet));
            Assert.AreEqual(path, found.Path, found.Message);
            Assert.AreEqual(reason, found.Reason, found.Message);

            XahauTransaction complete = transaction with
            {
                NetworkId = transaction.NetworkId ?? 21337,
                Sequence = transaction.Sequence ?? 7,
                Fee = transaction.Fee ?? XahauAmount.Native(12),
            };
            Assert.AreEqual(found.Message, Refusal(() => Wallet.Sign(complete)).Message);
        }

        private static XahauTransactionException Refusal(Action action) => Assert.ThrowsExactly<XahauTransactionException>(action);
    }
}
