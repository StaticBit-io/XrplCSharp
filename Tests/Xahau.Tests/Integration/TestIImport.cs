using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Imports;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>What an <c>Import</c> does: what it makes, what it copies, what it takes and what the node refuses.</summary>
    [TestClass]
    public class TestIImport
    {
        private const uint StandNetworkId = 21337;

        /// <summary>A thousand XRP in drops: far more than any starting bonus, so a credit for it would show.</summary>
        private const string BurnedDrops = "1000000000";

        [TestMethod]
        public async Task TestITheFirst_MakesTheAccountWithTheStartingBonusOnlyAndIsTakenOnce()
        {
            (string address, string seed) = await NewKeyAsync();
            (string regular, string regularSeed) = await NewKeyAsync();
            using LedgerKey master = LedgerKey.FromSeed(seed);
            using LedgerKey regularKey = LedgerKey.FromSeed(regularSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            string blob = XpopFixtures.Create(Inner(address, seed, regular, 7, BurnedDrops), "tesSUCCESS");
            Import import = new() { Account = address, Blob = blob };
            ImportAnalysis analysis =
                ImportAnalysis.For(XpopReader.Read(blob), import, XahauNetwork.Mainnet, null, accountIsKnownMissing: true);
            Assert.AreEqual(true, analysis.CreatesAccount);
            Assert.AreEqual(false, analysis.DisablesMasterKey);
            Assert.AreEqual(0, analysis.Problems.Count, string.Join('\n', analysis.Problems));

            // The wait for the outcome has no account to begin with and a transaction without a number.
            XahauTransactionOutcome outcome =
                await client.SubmitAndWait(import, new XahauWallet(master, client.Network), XahauSubmitOptions.WithoutRecord);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            Assert.AreEqual(0u, outcome.Transaction.Sequence);
            Assert.AreEqual(XahauAmount.Native(0), outcome.Transaction.Fee);
            AccountRootEntry root = (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;
            Assert.AreEqual(XahauAmount.Native(await StartingBonusAsync()), root.Balance);
            Assert.AreEqual(7u, root.ImportSequence);
            Assert.AreEqual(analysis.Keys!.RegularKey, root.RegularKey);
            Assert.AreEqual(0u, root.OwnerCount);
            Assert.IsFalse(root.EntryFlags!.Value.HasFlag(AccountRootFlags.DisableMaster));
            AffectedNode made = outcome.Transaction.Meta!.AffectedNodes!
                .Single(node => node.LedgerEntryTypeName == "AccountRoot");
            Assert.AreEqual(AffectedNodeKind.Created, made.Kind);
            ImportVLSequenceEntry list = (await EntryAsync<ImportVLSequenceEntry>(
                client, XahauLedgerEntrySelector.ImportVlSequence(XpopReader.Read(blob).PublisherKey)))!;
            Assert.AreEqual(1u, list.ImportSequence);

            // A new Import with the next Sequence and the proof that was taken.
            await SendAsync(client, master, import, "tefPAST_IMPORT_SEQ");
            AccountRootEntry after = (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;
            Assert.AreEqual(root.Balance, after.Balance);
            Assert.AreEqual(root.Sequence, after.Sequence);

            // Who holds the imported key controls the account.
            await SendAsync(client, regularKey, new AccountSet { Account = address, Domain = "6162" });
        }

        [TestMethod]
        public async Task TestITheFirst_CopiesASignerList()
        {
            (string address, string seed) = await NewKeyAsync();
            (string one, string oneSeed) = await NewKeyAsync();
            (string two, string twoSeed) = await NewKeyAsync();
            using LedgerKey master = LedgerKey.FromSeed(seed);
            using LedgerKey oneKey = LedgerKey.FromSeed(oneSeed);
            using LedgerKey twoKey = LedgerKey.FromSeed(twoSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            JsonObject inner = Inner(address, 7);
            inner["TransactionType"] = "SignerListSet";
            inner["SignerQuorum"] = 2;
            inner["SignerEntries"] = new JsonArray(
                new[] { one, two }.Select(signer => (JsonNode)new JsonObject
                {
                    ["SignerEntry"] = new JsonObject { ["Account"] = signer, ["SignerWeight"] = 1 },
                }).ToArray());
            string blob = XpopFixtures.Create(XpopFixtures.Sign(inner, seed), "tesSUCCESS");

            await SendAsync(client, master, new Import { Account = address, Blob = blob });

            AccountRootEntry root = (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;
            Assert.AreEqual(1u, root.OwnerCount);
            Assert.AreEqual(XahauAmount.Native(await StartingBonusAsync()), root.Balance);
            JsonObject objects = await XahauStand.CallAsync(
                "account_objects",
                new JsonObject { ["account"] = address, ["type"] = "signer_list", ["ledger_index"] = "validated" });
            JsonNode signers = objects["account_objects"]!.AsArray().Single()!;
            Assert.AreEqual(2u, signers["SignerQuorum"]!.GetValue<uint>());
            CollectionAssert.AreEquivalent(
                new[] { one, two },
                signers["SignerEntries"]!.AsArray()
                    .Select(entry => entry!["SignerEntry"]!["Account"]!.GetValue<string>()).ToArray());
            // Who holds the imported keys controls the account.
            await SendAsync(client, new[] { oneKey, twoKey }, new AccountSet { Account = address, Domain = "6162" });
        }

        [TestMethod]
        public async Task TestIATecResult_CopiesNothing()
        {
            (string address, string seed) = await NewKeyAsync();
            using LedgerKey master = LedgerKey.FromSeed(seed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            string blob = XpopFixtures.Create(
                Inner(address, seed, RequestStand.Nobody, 7, "12"), "tecNO_ALTERNATIVE_KEY");

            await SendAsync(client, master, new Import { Account = address, Blob = blob });

            AccountRootEntry root = (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;
            Assert.IsNull(root.RegularKey);
            Assert.AreEqual(7u, root.ImportSequence);
            Assert.AreEqual(XahauAmount.Native(await StartingBonusAsync()), root.Balance);
        }

        /// <summary>The keys of the account on Xahau are not asked: the key of the proof is enough.</summary>
        [TestMethod]
        public async Task TestIAnExistingAccount_TakesTheKeysOfAProofSignedWithAKeyItDoesNotHave()
        {
            Party[] parties = await PartiesAsync(2);
            using Party account = parties[0];
            using Party issuer = parties[1];
            (_, string strangerSeed) = await NewKeyAsync();
            (string regular, _) = await NewKeyAsync();
            using LedgerKey stranger = LedgerKey.FromSeed(strangerSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            long before = await DropsAsync(client, account);
            string blob = XpopFixtures.Create(Inner(account.Address, strangerSeed, regular, 7, BurnedDrops), "tesSUCCESS");
            Import import = new() { Account = account.Address, Blob = blob, Issuer = RequestStand.Nobody };

            XahauTransactionResponse refused = (await SendAsync(client, stranger, import, "tecNO_ISSUER"))!;
            XahauTransactionResponse taken = (await SendAsync(client, stranger, import with { Issuer = issuer.Address }))!;

            AccountRootEntry root = await AccountAsync(client, account);
            Assert.AreEqual(regular, root.RegularKey);
            Assert.AreEqual(7u, root.ImportSequence);
            Assert.IsTrue(refused.Fee!.TryGetDrops(out long first));
            Assert.IsTrue(taken.Fee!.TryGetDrops(out long second));
            // Nothing is added to an account that exists.
            Assert.AreEqual(before - first - second, await DropsAsync(client, account));
        }

        /// <summary>
        /// The node takes a first import that leaves no key, which the library refuses to sign, so here the node signs. Such an
        /// account is lost.
        /// </summary>
        [TestMethod]
        public async Task TestIALockedOutAccount_TakesNoKeys()
        {
            (string address, _) = await NewKeyAsync();
            (_, string otherSeed) = await NewKeyAsync();
            using LedgerKey other = LedgerKey.FromSeed(otherSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            JsonObject inner = Inner(address, 7);
            inner["TransactionType"] = "AccountSet";
            inner.Remove("RegularKey");
            JsonObject signed = await XahauStand.CallAsync("sign", new JsonObject
            {
                ["offline"] = true,
                ["secret"] = otherSeed,
                ["tx_json"] = new JsonObject
                {
                    ["TransactionType"] = "Import",
                    ["Account"] = address,
                    ["Blob"] = XpopFixtures.Create(XpopFixtures.Sign(inner, otherSeed), "tesSUCCESS"),
                    ["Sequence"] = 0,
                    ["Fee"] = "0",
                },
            });

            JsonNode first = await XahauStand.SubmitBlobAsync(signed["tx_blob"]!.GetValue<string>());

            Assert.AreEqual("tesSUCCESS", first["engine_result"]!.GetValue<string>(), first.ToJsonString());
            AccountRootEntry root = (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;
            Assert.IsTrue(root.EntryFlags!.Value.HasFlag(AccountRootFlags.DisableMaster));
            Assert.IsNull(root.RegularKey);
            string keys = XpopFixtures.Create(Inner(address, otherSeed, RequestStand.Nobody, 8, "12"), "tesSUCCESS");

            await SendAsync(client, other, new Import { Account = address, Blob = keys }, "tefIMPORT_BLACKHOLED");
        }

        [TestMethod]
        public async Task TestIRemovingTheOnlySignerList_LeavesNobodyWhoCanSign()
        {
            using Party account = (await PartiesAsync(1))[0];
            (string signer, _) = await NewKeyAsync();
            (_, string strangerSeed) = await NewKeyAsync();
            using LedgerKey stranger = LedgerKey.FromSeed(strangerSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, account, new SignerListSet
            {
                Account = account.Address,
                SignerQuorum = 1,
                SignerEntries = [new SignerEntry { Account = signer, SignerWeight = 1 }],
            });
            await SendAsync(client, account, new AccountSet { Account = account.Address, SetFlag = AccountSetAsfFlag.asfDisableMaster });
            JsonObject inner = Inner(account.Address, 7);
            inner["TransactionType"] = "SignerListSet";
            inner["SignerQuorum"] = 0;
            string blob = XpopFixtures.Create(XpopFixtures.Sign(inner, strangerSeed), "tesSUCCESS");
            Import import = new() { Account = account.Address, Blob = blob };
            ImportAnalysis analysis = ImportAnalysis.For(
                XpopReader.Read(blob), import, XahauNetwork.Mainnet, await AccountAsync(client, account),
                accountIsKnownMissing: false);

            await SendAsync(client, stranger, import);

            Assert.IsTrue(analysis.Problems.Any(problem => problem.Contains("last way to sign")), string.Join('\n', analysis.Problems));
            AccountRootEntry root = await AccountAsync(client, account);
            Assert.IsTrue(root.EntryFlags!.Value.HasFlag(AccountRootFlags.DisableMaster));
            Assert.IsNull(root.RegularKey);
            Assert.AreEqual(0u, root.OwnerCount);
            Assert.AreEqual(0, (await SignerListsAsync(account.Address)).Count);
            (string other, _) = await NewKeyAsync();
            string keys = XpopFixtures.Create(Inner(account.Address, strangerSeed, other, 8, "12"), "tesSUCCESS");
            await SendAsync(client, stranger, import with { Blob = keys }, "tefIMPORT_BLACKHOLED");
        }

        [TestMethod]
        public async Task TestIAnImport_RemovesTheRegularKey()
        {
            using Party account = (await PartiesAsync(1))[0];
            (string regular, _) = await NewKeyAsync();
            (_, string strangerSeed) = await NewKeyAsync();
            using LedgerKey stranger = LedgerKey.FromSeed(strangerSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, account, new SetRegularKey { Account = account.Address, RegularKey = regular });
            string blob = XpopFixtures.Create(
                XpopFixtures.Sign(Inner(account.Address, 7), strangerSeed), "tesSUCCESS");

            await SendAsync(client, stranger, new Import { Account = account.Address, Blob = blob });

            AccountRootEntry root = await AccountAsync(client, account);
            Assert.IsNull(root.RegularKey);
            Assert.AreEqual(7u, root.ImportSequence);
        }

        [TestMethod]
        public async Task TestIASignerListThatTheReserveDoesNotPay_IsLeftOutAndTheImportSucceeds()
        {
            TestAccount funded = await XahauStand.FundAsync(1_900_000);
            using Party account = new(funded);
            (string old, _) = await NewKeyAsync();
            (_, string strangerSeed) = await NewKeyAsync();
            using LedgerKey stranger = LedgerKey.FromSeed(strangerSeed);
            await using XahauClient client = await RpcStand.ConnectAsync();
            // Four tickets: the reserve is 1.8 XAH, and a list would raise it to 2.
            await SendAsync(client, account, new TicketCreate { Account = account.Address, TicketCount = 4 });
            JsonObject inner = Inner(account.Address, 7);
            inner["TransactionType"] = "SignerListSet";
            inner["SignerQuorum"] = 1;
            inner["SignerEntries"] = new JsonArray(
                new JsonObject { ["SignerEntry"] = new JsonObject { ["Account"] = old, ["SignerWeight"] = 1 } });
            string blob = XpopFixtures.Create(XpopFixtures.Sign(inner, strangerSeed), "tesSUCCESS");
            Import import = new() { Account = account.Address, Blob = blob };
            ImportAnalysis analysis = ImportAnalysis.For(
                XpopReader.Read(blob), import, XahauNetwork.Mainnet, await AccountAsync(client, account),
                accountIsKnownMissing: false);

            await SendAsync(client, stranger, import);

            Assert.IsTrue(analysis.Problems.Any(problem => problem.Contains("reserve")), string.Join('\n', analysis.Problems));
            Assert.AreEqual(7u, (await AccountAsync(client, account)).ImportSequence);
            Assert.AreEqual(0, (await SignerListsAsync(account.Address)).Count);
        }

        private static async Task<JsonArray> SignerListsAsync(string address)
        {
            JsonObject objects = await XahauStand.CallAsync(
                "account_objects",
                new JsonObject { ["account"] = address, ["type"] = "signer_list", ["ledger_index"] = "validated" });
            return objects["account_objects"]!.AsArray();
        }

        private static async Task<(string Address, string Seed)> NewKeyAsync()
        {
            JsonObject wallet = await XahauStand.CallAsync("wallet_propose", new JsonObject { ["key_type"] = "secp256k1" });
            return (wallet["account_id"]!.GetValue<string>(), wallet["master_seed"]!.GetValue<string>());
        }

        /// <summary>A SetRegularKey of the XRP Ledger without its key and signature.</summary>
        private static JsonObject Inner(string address, uint sequence) => new()
        {
            ["TransactionType"] = "SetRegularKey",
            ["Account"] = address,
            ["Sequence"] = sequence,
            ["Fee"] = "12",
            ["OperationLimit"] = StandNetworkId,
        };

        private static JsonObject Inner(string address, string signer, string regularKey, uint sequence, string fee)
        {
            JsonObject inner = Inner(address, sequence);
            inner["RegularKey"] = regularKey;
            inner["Fee"] = fee;
            return XpopFixtures.Sign(inner, signer);
        }

        /// <summary>The base reserve and five times the reserve of an object, <c>Import.h:35-92</c>.</summary>
        private static async Task<long> StartingBonusAsync()
        {
            JsonObject state = await XahauStand.CallAsync("server_state", new JsonObject());
            JsonNode ledger = state["state"]!["validated_ledger"]!;
            return ledger["reserve_base"]!.GetValue<long>() + 5 * ledger["reserve_inc"]!.GetValue<long>();
        }
    }
}
