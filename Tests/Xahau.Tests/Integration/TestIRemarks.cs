using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary><c>SetRemarks</c> made with the class of the library: on an account, a URI token and a trust line.</summary>
    [TestClass]
    public class TestIRemarks
    {
        [TestMethod]
        public async Task TestISetRemarks_OnAnAccountKeepsAnImmutableOne()
        {
            Party[] parties = await PartiesAsync(2);
            using Party party = parties[0];
            using Party other = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            SetRemarks set = new()
            {
                Account = party.Address,
                ObjectId = LedgerIds.AccountRoot(party.Address),
                Remarks = [Remark.FromText("b", "2", isImmutable: true), Remark.FromText("a", "1")],
            };

            XahauTransactionResponse sent = (await SendAsync(client, party, set))!;

            Assert.AreEqual(XahauAmount.Native(10 + 4), sent.Fee, "A drop for each byte of the names and values.");
            AccountRootEntry account = await AccountAsync(client, party);
            CollectionAssert.AreEqual(new[] { "a", "b" }, account.Remarks!.Select(remark => remark.NameText).ToArray());
            Assert.AreEqual(RemarkFlags.Immutable, account.Remarks![1].EntryFlags);
            Assert.AreEqual(0u, account.OwnerCount, "Remarks add nothing to the reserve.");

            await SendAsync(client, party, set with { Remarks = [Remark.FromText("b", "3")] }, "tecIMMUTABLE");
            await SendAsync(client, party, set with { Remarks = [Remark.FromText("b", null)] }, "tecIMMUTABLE");
            // The value that it has, and the removal of what is not there, succeed and change nothing.
            await SendAsync(client, party, set with { Remarks = [Remark.FromText("b", "2"), Remark.FromText("c", null)] });
            await SendAsync(client, party, set with { Remarks = [Remark.FromText("a", null)] });
            await SendAsync(client, other, set with { Account = other.Address }, "tecNO_PERMISSION");
            await SendAsync(client, party, set with { ObjectId = WalletTransactions.Hash }, "tecNO_TARGET");

            Remark kept = (await AccountAsync(client, party)).Remarks!.Single();
            Assert.AreEqual("b", kept.NameText);
            Assert.AreEqual("2", kept.ValueText);
        }

        [TestMethod]
        public async Task TestISetRemarks_TheSameValueWithTheImmutableFlagMakesARemarkImmutable()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            SetRemarks set = new()
            {
                Account = party.Address,
                ObjectId = LedgerIds.AccountRoot(party.Address),
                Remarks = [Remark.FromText("k", "v")],
            };
            await SendAsync(client, party, set);
            Assert.IsNull((await AccountAsync(client, party)).Remarks!.Single().Flags);

            await SendAsync(client, party, set with { Remarks = [Remark.FromText("k", "v", isImmutable: true)] });

            Assert.AreEqual(RemarkFlags.Immutable, (await AccountAsync(client, party)).Remarks!.Single().EntryFlags);
            await SendAsync(client, party, set with { Remarks = [Remark.FromText("k", "w")] }, "tecIMMUTABLE");
        }

        /// <summary>The issuer of a URI token has the say, not its owner, and the owner can still burn it.</summary>
        [TestMethod]
        public async Task TestISetRemarks_OnAUriTokenIsForItsIssuerAndDoesNotHoldIt()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party owner = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            URITokenMint mint = new()
            {
                Account = issuer.Address,
                URI = URITokenMint.UriFromText("remarks"),
                Amount = XahauAmount.Native(1),
                Destination = owner.Address,
            };
            string id = LedgerIds.UriToken(issuer.Address, "remarks"u8.ToArray());
            await SendAsync(client, issuer, mint);
            await SendAsync(client, owner, new URITokenBuy
            {
                Account = owner.Address,
                URITokenId = id,
                Amount = XahauAmount.Native(1),
            });
            SetRemarks set = new()
            {
                Account = issuer.Address,
                ObjectId = id,
                Remarks = [Remark.FromText("serial", "1", isImmutable: true)],
            };
            Task<URITokenEntry?> Token() => EntryAsync<URITokenEntry>(client, XahauLedgerEntrySelector.Index(id));

            await SendAsync(client, owner, set with { Account = owner.Address }, "tecNO_PERMISSION");
            await SendAsync(client, issuer, set);
            Assert.AreEqual("1", (await Token())!.Remarks!.Single().ValueText);

            await SendAsync(client, owner, new URITokenBurn { Account = owner.Address, URITokenId = id });
            Assert.IsNull(await Token());
        }

        [TestMethod]
        public async Task TestISetRemarks_OnATrustLineIsForTheIssuer()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });
            SetRemarks set = new()
            {
                Account = issuer.Address,
                ObjectId = LedgerIds.RippleState(issuer.Address, holder.Address, "USD"),
                Remarks = [Remark.FromText("kyc", "passed")],
            };

            await SendAsync(client, holder, set with { Account = holder.Address }, "tecNO_PERMISSION");
            await SendAsync(client, issuer, set);

            Assert.AreEqual("passed", (await LineAsync(client, issuer, holder))!.Remarks!.Single().ValueText);
        }
    }
}
