using System.Collections.Generic;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>The classes for rewards, cron and remarks. What holds for every class is in <see cref="TestURequestClasses"/>.</summary>
    [TestClass]
    public class TestURewardRequests
    {
        private const string One = WalletTransactions.One;
        private const string Hash = WalletTransactions.Hash;
        private const string Genesis = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly string Sender = Key.DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new ClaimReward { Account = Sender, Issuer = Genesis },
            new ClaimReward { Account = Sender, Issuer = One, ClaimCurrency = XahauIssue.Issued("USD", One) },
            new ClaimReward { Account = Sender, TypeFlags = ClaimRewardFlags.tfOptOut },
            new CronSet { Account = Sender, StartTime = 0 },
            new CronSet { Account = Sender, StartTime = 800_000_000, DelaySeconds = 3600, RepeatCount = 256 },
            new CronSet { Account = Sender, TypeFlags = CronSetFlags.tfCronUnset },
            new SetRemarks
            {
                Account = Sender,
                ObjectId = Hash,
                Remarks =
                [
                    Remark.FromText("name", "value"),
                    Remark.FromText("kept", "for ever", isImmutable: true),
                    Remark.FromText("gone", null),
                ],
            },
        ];

        [TestMethod]
        public void TestURemark_IsMadeFromTextAndReadBack()
        {
            Remark remark = Remark.FromText("a", "\u00E9", isImmutable: true);
            Assert.AreEqual("61", remark.RemarkName);
            Assert.AreEqual("C3A9", remark.RemarkValue);
            Assert.AreEqual(1u, remark.Flags);
            Assert.AreEqual("a", remark.NameText);
            Assert.AreEqual("\u00E9", remark.ValueText);

            Remark removal = Remark.FromText("a", null);
            Assert.IsNull(removal.RemarkValue);
            Assert.IsNull(removal.ValueText);
            Assert.IsNull(removal.Flags);
            Assert.IsNull(new Remark { RemarkName = "FF" }.NameText);

            Assert.ThrowsExactly<System.ArgumentNullException>(() => Remark.FromText(null!, "v"));
            Assert.Throws<System.ArgumentException>(() => Remark.FromText("\uD800", "v"));
        }

        [TestMethod]
        public void TestUClaimReward_HasTheJsonOfTheNode()
        {
            ClaimReward claim = new() { Account = Sender, Issuer = One, ClaimCurrency = XahauIssue.Issued("USD", One) };

            Assert.IsTrue(
                JsonNode.DeepEquals(
                    JsonNode.Parse($$$"""
                        {"TransactionType":"ClaimReward","Account":"{{{Sender}}}","Issuer":"{{{One}}}",
                         "ClaimCurrency":{"currency":"USD","issuer":"{{{One}}}"}}
                        """),
                    claim.ToJson()),
                claim.ToString());
        }

        [TestMethod]
        public void TestUMistakes_AreFoundByTheRulesOfTheWallet()
        {
            AssertRefused(new ClaimReward { Account = Sender }, "Issuer");
            AssertRefused(new ClaimReward { Account = Sender, Issuer = One }, "Issuer");
            AssertRefused(
                new ClaimReward { Account = Sender, Issuer = Genesis, ClaimCurrency = XahauIssue.Issued("USD", One) },
                "Issuer");
            AssertRefused(
                new ClaimReward
                {
                    Account = Sender,
                    TypeFlags = ClaimRewardFlags.tfOptOut | ClaimRewardFlags.tfFullyCanonicalSig,
                },
                "Flags");
            AssertRefused(new CronSet { Account = Sender }, "StartTime");
            AssertRefused(new CronSet { Account = Sender, StartTime = 0, RepeatCount = 1 }, "DelaySeconds");
            AssertRefused(
                new CronSet { Account = Sender, TypeFlags = CronSetFlags.tfCronUnset, StartTime = 0 }, "StartTime");
            AssertRefused(
                new SetRemarks { Account = Sender, ObjectId = Hash, Remarks = [Remark.FromText("a", null, isImmutable: true)] },
                "Remarks[0].Remark.Flags");
            AssertRefused(
                new SetRemarks
                {
                    Account = Sender,
                    ObjectId = Hash,
                    Remarks = [Remark.FromText("a", "1"), Remark.FromText("a", "2")],
                },
                "Remarks[1].Remark.RemarkName");
        }

        private static void AssertRefused(XahauTransaction transaction, string path)
        {
            XahauTransactionException found = Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Check(transaction, XahauNetwork.Mainnet));
            Assert.AreEqual(path, found.Path, found.Message);
        }
    }
}
