using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Wallet;

namespace Xrpl.Tests.Sugar
{
    [TestClass]
    public class TestUSubmitMultiAndDeleteBlockers
    {
        private const string Account = "rPEPPER7kfTD9w2To4CQk6UCfuHM9c6GDY";

        private static Dictionary<string, object> UnsignedPayment() => new Dictionary<string, object>
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Account,
            ["Destination"] = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh",
            ["Amount"] = "1000000",
            ["Fee"] = "36",
            ["Sequence"] = 1u,
            ["Flags"] = 0u,
            ["SigningPubKey"] = "",
        };

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUSubmitMulti_PassesFailHard(bool failHard)
        {
            FakeClient fake = FakeClient.Create(out IXrplClient client);
            XrplWallet[] wallets = { XrplWallet.Generate(), XrplWallet.Generate() };

            await client.SubmitMulti(UnsignedPayment(), wallets, autofill: false, failHard: failHard);

            Assert.IsNotNull(fake.Submitted);
            Assert.AreEqual(failHard, fake.Submitted.FailHard);
        }

        private static List<BaseLedgerEntry> Entries(params LedgerEntryType[] types) =>
            types.Select(type => new BaseLedgerEntry { LedgerEntryType = type }).ToList();

        [TestMethod]
        [DataRow(LedgerEntryType.AMM)]
        [DataRow(LedgerEntryType.Bridge)]
        [DataRow(LedgerEntryType.Check)]
        [DataRow(LedgerEntryType.Escrow)]
        [DataRow(LedgerEntryType.Loan)]
        [DataRow(LedgerEntryType.LoanBroker)]
        [DataRow(LedgerEntryType.MPToken)]
        [DataRow(LedgerEntryType.MPTokenIssuance)]
        [DataRow(LedgerEntryType.NFTokenPage)]
        [DataRow(LedgerEntryType.PayChannel)]
        [DataRow(LedgerEntryType.PermissionedDomain)]
        [DataRow(LedgerEntryType.RippleState)]
        [DataRow(LedgerEntryType.Sponsorship)]
        [DataRow(LedgerEntryType.TransactionProposal)]
        [DataRow(LedgerEntryType.Vault)]
        [DataRow(LedgerEntryType.XChainOwnedClaimID)]
        [DataRow(LedgerEntryType.XChainOwnedCreateAccountClaimID)]
        public async Task TestUCheckAccountDeleteBlockers_ThrowsWhenTheAccountHasBlockers(LedgerEntryType type)
        {
            FakeClient fake = FakeClient.Create(out IXrplClient client);
            fake.Pages.Add(Entries(LedgerEntryType.Ticket, type));

            XrplException error = await Assert.ThrowsExactlyAsync<XrplException>(
                () => client.CheckAccountDeleteBlockers(new Dictionary<string, object> { ["Account"] = Account }));

            StringAssert.Contains(error.Message, type.ToString());
            Assert.IsNull(fake.ObjectRequests[0].DeletionBlockersOnly, "the node's filter leaves types out before xrpld 3.6.0");
        }

        [TestMethod]
        public async Task TestUCheckAccountDeleteBlockers_PassesWithObjectsTheDeletionRemoves()
        {
            FakeClient fake = FakeClient.Create(out IXrplClient client);
            fake.Pages.Add(Entries(
                LedgerEntryType.Credential,
                LedgerEntryType.Delegate,
                LedgerEntryType.DepositPreauth,
                LedgerEntryType.DID,
                LedgerEntryType.NFTokenOffer,
                LedgerEntryType.Offer,
                LedgerEntryType.Oracle,
                LedgerEntryType.SignerList,
                LedgerEntryType.Ticket));

            await client.CheckAccountDeleteBlockers(new Dictionary<string, object> { ["Account"] = Account });
        }

        /// <summary>The later pages are read from the ledger of the first one.</summary>
        [TestMethod]
        public async Task TestUCheckAccountDeleteBlockers_ThrowsForABlockerOnALaterPage()
        {
            FakeClient fake = FakeClient.Create(out IXrplClient client);
            fake.Pages.Add(Entries(LedgerEntryType.Offer));
            fake.Pages.Add(Entries());
            fake.Pages.Add(Entries(LedgerEntryType.Loan));

            await Assert.ThrowsExactlyAsync<XrplException>(
                () => client.CheckAccountDeleteBlockers(new Dictionary<string, object> { ["Account"] = Account }));

            Assert.AreEqual(3, fake.ObjectRequests.Count);
            Assert.AreEqual(LedgerIndexType.Validated, fake.ObjectRequests[0].LedgerIndex.LedgerIndexType);
            Assert.IsNull(fake.ObjectRequests[0].Marker);
            Assert.AreEqual(FakeClient.Ledger, fake.ObjectRequests[2].LedgerIndex.Index);
            Assert.AreEqual("page 2", fake.ObjectRequests[2].Marker);
        }

        [TestMethod]
        public async Task TestUCheckAccountDeleteBlockers_PassesWithoutBlockers()
        {
            FakeClient fake = FakeClient.Create(out IXrplClient client);
            fake.Pages.Add(Entries());

            await client.CheckAccountDeleteBlockers(new Dictionary<string, object> { ["Account"] = Account });
        }

        /// <summary>IXrplClient answering submit and account_objects; anything else fails the test.</summary>
        public class FakeClient : DispatchProxy
        {
            public SubmitRequest Submitted { get; private set; }

            public const uint Ledger = 100;

            public List<List<BaseLedgerEntry>> Pages { get; } = new List<List<BaseLedgerEntry>>();

            public List<AccountObjectsRequest> ObjectRequests { get; } = new List<AccountObjectsRequest>();

            public static FakeClient Create(out IXrplClient client)
            {
                client = Create<IXrplClient, FakeClient>();
                return (FakeClient)(object)client;
            }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                switch (targetMethod?.Name)
                {
                    case nameof(IXrplClient.GRequest) when args[0] is SubmitRequest submit:
                        Submitted = submit;
                        return Task.FromResult(new XrplResponse<Submit>(new Submit(), default, null, null, null, null, false));
                    case nameof(IXrplClient.AccountObjects):
                        ObjectRequests.Add((AccountObjectsRequest)args[0]);
                        AccountObjects objects = new AccountObjects
                        {
                            AccountObjectList = Pages[ObjectRequests.Count - 1],
                            LedgerIndex = Ledger,
                            Marker = ObjectRequests.Count < Pages.Count ? $"page {ObjectRequests.Count}" : null,
                        };
                        return Task.FromResult(new XrplResponse<AccountObjects>(objects, default, null, null, null, null, false));
                    default:
                        throw new NotSupportedException(targetMethod?.Name);
                }
            }
        }
    }
}
