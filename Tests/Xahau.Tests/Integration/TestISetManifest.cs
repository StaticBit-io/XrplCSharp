using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;
using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary><c>SetManifest</c> against a node, with keys of a validator that the test makes.</summary>
    [TestClass]
    public class TestISetManifest
    {
        private const long Funds = 10_000_000;
        private const ulong BaseFee = 10;

        [TestMethod]
        public async Task TestISetManifest_PutsTheManifestOnTheLedger()
        {
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = TestManifests.Key();
            using LedgerKey signing = TestManifests.Key("secp256k1");
            await FundAsync(client, master);
            string manifest = TestManifests.Make(master, signing, 1, "example.com");

            XahauTransactionOutcome outcome = await RelayAsync(client, manifest);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            string hash = outcome.Transaction.Hash!;
            SetManifestResponse read = (SetManifestResponse)(await CallAsync<XahauTransactionResponse>(
                client, new TxRequest { Transaction = hash })).Result;
            Assert.AreEqual(1u, read.Manifest!.Sequence);
            Assert.AreEqual(master.DerivedAddress, read.Account);
            Assert.IsTrue(read.Fee!.TryGetDrops(out long fee));

            ManifestEntry entry = (await ManifestAsync(client, master))!;
            Assert.AreEqual(master.DerivedAddress, entry.Account);
            Assert.AreEqual(signing.PublicKey, entry.SigningPubKey);
            Assert.AreEqual(1u, entry.Sequence);
            Assert.AreEqual(Convert.ToHexString("example.com"u8), entry.Domain);
            Assert.AreEqual(LedgerIds.Manifest(signing.PublicKey), entry.ManifestId);
            Assert.AreEqual(entry.Id, (await ManifestAsync(client, signing))!.ManifestId);

            AccountRootEntry account = await RootAsync(client, master);
            Assert.AreEqual(entry.Id, account.ManifestId);
            Assert.IsTrue(account.Balance!.TryGetDrops(out long balance));
            Assert.AreEqual(Funds - fee, balance, "The account of the master key pays.");

            // The same manifest is the same transaction: it is not paid for twice.
            XahauTransactionOutcome again = await RelayAsync(client, manifest);
            Assert.AreEqual(hash, again.Transaction.Hash);
            Assert.AreEqual(SubmitOutcome.Succeeded, again.Outcome);
            Assert.AreEqual(account.Balance, (await RootAsync(client, master)).Balance);
        }

        [TestMethod]
        public async Task TestISetManifest_TakesOnlyAHigherNumberAndNothingAfterARevocation()
        {
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = TestManifests.Key("secp256k1");
            using LedgerKey first = TestManifests.Key();
            using LedgerKey second = TestManifests.Key();
            await FundAsync(client, master);
            await RelayAsync(client, TestManifests.Make(master, first, 1));

            await RelayAsync(client, TestManifests.Make(master, second, 2));
            Assert.IsNull(await ManifestAsync(client, first));
            Assert.AreEqual(2u, (await ManifestAsync(client, second))!.Sequence);

            using LedgerKey third = TestManifests.Key();
            string older = TestManifests.Make(master, third, 1, "older.example.com");
            Assert.AreEqual("tefPAST_MANIFEST_SEQ", await AnswerAsync(client, older));
            Assert.AreEqual("tefPAST_MANIFEST_SEQ", await AnswerAsync(client, TestManifests.Make(master, third, 2)));
            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => ManifestRelay.SubmitAndWait(client, older, XahauSubmitOptions.WithoutRecord, TimeSpan.FromSeconds(8), default).WaitAsync(Limit));
            Assert.AreEqual("tefPAST_MANIFEST_SEQ", unknown.PreliminaryResult);

            await RelayAsync(client, TestManifests.Make(master, null, uint.MaxValue));
            Assert.AreEqual(uint.MaxValue, (await ManifestAsync(client, master))!.Sequence);
            Assert.IsNull(await ManifestAsync(client, second));
            Assert.AreEqual("tefREVOKED_MANIFEST", await AnswerAsync(client, TestManifests.Make(master, third, 3)));
        }

        [TestMethod]
        public async Task TestISetManifest_OfAnAccountThatIsNotThereIsNotTaken()
        {
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = TestManifests.Key();
            using LedgerKey signing = TestManifests.Key();

            Assert.AreEqual("terNO_ACCOUNT", await AnswerAsync(client, TestManifests.Make(master, signing)));
        }

        [TestMethod]
        public async Task TestISetManifest_InAnotherFormIsRefused()
        {
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = TestManifests.Key();
            using LedgerKey signing = TestManifests.Key();
            await FundAsync(client, master);
            string manifest = TestManifests.Make(master, signing);
            string good = ManifestRelay.Build(manifest, client.Network, BaseFee).Blob;

            JsonObject longer = XahauBinary.Decode(good, out _)!;
            longer["LastLedgerSequence"] = 1_000_000;
            string oneMore = XahauBinary.Encode(longer);
            // The library does not send it, so the node is asked without the library.
            await Assert.ThrowsExactlyAsync<XahauTransactionException>(() => client.Submit(oneMore, XahauSubmitOptions.WithoutRecord));
            await AssertNodeRefusesAsync(oneMore, "not canonical");

            JsonObject forged = XahauBinary.Decode(good, out _)!;
            forged["Manifest"]!["Sequence"] = 2;
            await AssertNodeRefusesAsync(XahauBinary.Encode(forged), "Manifest signature is bad");

            XahauNodeException fee = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => client.Submit(ManifestRelay.Build(manifest, client.Network, 2 * BaseFee), XahauSubmitOptions.WithoutRecord).WaitAsync(Limit));
            Assert.AreEqual("invalidTransaction", fee.Error);
            StringAssert.Contains(fee.ErrorException, "canonical SetManifest fee");

            // None of them cost anything, and the one form is taken.
            Assert.IsTrue((await RootAsync(client, master)).Balance!.TryGetDrops(out long balance));
            Assert.AreEqual(Funds, balance);
            Assert.AreEqual(SubmitOutcome.Succeeded, (await RelayAsync(client, manifest)).Outcome);
        }

        private static async Task FundAsync(XahauClient client, LedgerKey master)
        {
            using Party sender = (await PartiesAsync(1))[0];
            await SendAsync(client, sender, new Payment
            {
                Account = sender.Address,
                Destination = master.DerivedAddress,
                Amount = XahauAmount.Native(Funds),
            });
        }

        private static Task<XahauTransactionOutcome> RelayAsync(XahauClient client, string manifest)
            => ManifestRelay.SubmitAndWait(client, manifest, XahauSubmitOptions.WithoutRecord, Limit, default).WaitAsync(Limit);

        private static async Task<string> AnswerAsync(XahauClient client, string manifest)
            => (await client.Submit(ManifestRelay.Build(manifest, client.Network, BaseFee), XahauSubmitOptions.WithoutRecord)
                .WaitAsync(Limit)).EngineResult;

        private static async Task AssertNodeRefusesAsync(string blob, string reason)
        {
            JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = blob });
            Assert.AreEqual("invalidTransaction", answer["error"]?.GetValue<string>(), answer.ToJsonString());
            StringAssert.Contains(answer["error_exception"]!.GetValue<string>(), reason);
        }

        private static Task<ManifestEntry?> ManifestAsync(XahauClient client, LedgerKey key)
            => EntryAsync<ManifestEntry>(client, XahauLedgerEntrySelector.Manifest(key.PublicKey));

        private static async Task<AccountRootEntry> RootAsync(XahauClient client, LedgerKey key)
            => (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(key.DerivedAddress)))!;
    }
}
