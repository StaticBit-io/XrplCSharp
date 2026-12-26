using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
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
    /// <summary><c>CronSet</c> made with the class of the library, and the <c>Cron</c> transactions that the network makes.</summary>
    [TestClass]
    public class TestICron
    {
        private const long ReserveBase = 1_000_000;
        private const long ReserveIncrement = 200_000;

        [TestMethod]
        public async Task TestICronSet_IsPaidInAdvanceReplacedAndRemoved()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            uint later = (uint)RpcStand.LedgerNow + 3600;
            CronSet set = new() { Account = party.Address, StartTime = later, DelaySeconds = 100, RepeatCount = 2 };

            await SendAsync(client, party, set with { StartTime = 1 }, "tecEXPIRED");
            XahauTransactionResponse sent = (await SendAsync(client, party, set))!;

            Assert.AreEqual(XahauAmount.Native(10 * (2 + 2)), sent.Fee, "All runs are paid with the CronSet.");
            CronEntry first = (await CronAsync(client, party))!;
            Assert.AreEqual(later, first.StartTime);
            Assert.AreEqual(100u, first.DelaySeconds);
            Assert.AreEqual(2u, first.RepeatCount);
            Assert.AreEqual(party.Address, first.Owner);
            Assert.AreEqual(1u, (await AccountAsync(client, party)).OwnerCount);

            // A second one takes the place of the first.
            await SendAsync(client, party, new CronSet { Account = party.Address, StartTime = later + 3600 });
            Assert.IsNull(await EntryAsync<CronEntry>(
                client, XahauLedgerEntrySelector.Index(LedgerIds.Cron(later, party.Address))));
            CronEntry second = (await CronAsync(client, party))!;
            Assert.AreEqual(later + 3600, second.StartTime);
            Assert.AreEqual(0u, second.RepeatCount);
            Assert.AreEqual(1u, (await AccountAsync(client, party)).OwnerCount);

            CronSet unset = new() { Account = party.Address, TypeFlags = CronSetFlags.tfCronUnset };
            XahauTransactionResponse removed = (await SendAsync(client, party, unset))!;
            Assert.AreEqual(XahauAmount.Native(10), removed.Fee);
            Assert.IsNull(await CronAsync(client, party));
            Assert.AreEqual(0u, (await AccountAsync(client, party)).OwnerCount);
            // With nothing to remove it succeeds too.
            await SendAsync(client, party, unset);
        }

        [TestMethod]
        public async Task TestICron_RunsTheCollectHooksOfTheAccountAndTakesTheirFees()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Accept, collect: true);
            using Party party = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfTshCollect });

            await SendAsync(client, party, new CronSet { Account = party.Address, StartTime = 0, DelaySeconds = 1, RepeatCount = 1 });
            List<JsonNode> runs = await RunsAsync(client, party);

            Assert.AreEqual(2, runs.Count, "The first run and one repeat.");
            Assert.AreNotEqual(runs[0]["tx"]!["ledger_index"]!.GetValue<uint>(), runs[1]["tx"]!["ledger_index"]!.GetValue<uint>());
            foreach (JsonNode run in runs)
            {
                Assert.AreEqual("tesSUCCESS", run["meta"]!["TransactionResult"]!.GetValue<string>(), run.ToJsonString());
                JsonNode execution = run["meta"]!["HookExecutions"]!.AsArray().Single()!["HookExecution"]!;
                Assert.AreEqual(party.Address, execution["HookAccount"]!.GetValue<string>());
                Assert.IsTrue(PaidByOwner(run, party) > 0, $"The account pays for the hook: {run.ToJsonString()}");
            }
            Assert.AreEqual(1u, (await AccountAsync(client, party)).OwnerCount, "Only the hook is left.");
        }

        [TestMethod]
        public async Task TestICron_WithoutTshCollectRunsNothing()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Accept, collect: true);
            using Party party = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, party, new CronSet { Account = party.Address, StartTime = 0 });
            List<JsonNode> runs = await RunsAsync(client, party);

            JsonNode run = runs.Single();
            Assert.AreEqual("tesSUCCESS", run["meta"]!["TransactionResult"]!.GetValue<string>(), run.ToJsonString());
            Assert.IsNull(run["meta"]!["HookExecutions"], run.ToJsonString());
            Assert.AreEqual(0L, PaidByOwner(run, party));
        }

        [TestMethod]
        public async Task TestICron_DoesNotRunAHookWithoutHsfCollect()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            // Flags of its own: without any it would take those that another test gave the definition of this code.
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Accept, collect: false);
            using Party party = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfTshCollect });

            await SendAsync(client, party, new CronSet { Account = party.Address, StartTime = 0 });
            List<JsonNode> runs = await RunsAsync(client, party);

            JsonNode run = runs.Single();
            Assert.AreEqual("tesSUCCESS", run["meta"]!["TransactionResult"]!.GetValue<string>(), run.ToJsonString());
            Assert.IsNull(run["meta"]!["HookExecutions"], run.ToJsonString());
            Assert.AreEqual(0L, PaidByOwner(run, party));
        }

        /// <summary>
        /// The account is left with its reserve alone, so it cannot pay for the hook of a run. The last run frees the reserve
        /// of the cron before the hook is called, and the hook is paid from it.
        /// </summary>
        [TestMethod]
        public async Task TestICron_SkipsTheHooksOfAnAccountThatCannotPay()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Accept, collect: true);
            using Party party = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfTshCollect });
            await SendAsync(client, party, new CronSet
            {
                Account = party.Address,
                StartTime = (uint)RpcStand.LedgerNow + 40,
                DelaySeconds = 1,
                RepeatCount = 1,
            });

            AccountRootEntry root = await AccountAsync(client, party);
            long reserve = ReserveBase + ReserveIncrement * root.OwnerCount!.Value;
            Payment empty = new() { Account = party.Address, Destination = RpcStand.Genesis, Amount = XahauAmount.Native(1) };
            Payment filled = await client.Autofill(empty, AutofillOptions.SignedBy(party.Key));
            Assert.IsTrue(filled.Fee!.TryGetDrops(out long fee));
            await SendAsync(
                client, party, empty with { Amount = XahauAmount.Native(await DropsAsync(client, party) - reserve - fee) });
            Assert.AreEqual(reserve, await DropsAsync(client, party));
            List<JsonNode> runs = await RunsAsync(client, party);

            Assert.AreEqual(2, runs.Count);
            Assert.AreEqual("tesSUCCESS", runs[0]["meta"]!["TransactionResult"]!.GetValue<string>(), runs[0].ToJsonString());
            Assert.IsNull(runs[0]["meta"]!["HookExecutions"], runs[0].ToJsonString());
            Assert.AreEqual(0L, PaidByOwner(runs[0], party));
            Assert.IsNotNull(runs[1]["meta"]!["HookExecutions"], runs[1].ToJsonString());
            Assert.IsTrue(PaidByOwner(runs[1], party) > 0, runs[1].ToJsonString());
        }

        private static async Task<CronEntry?> CronAsync(IXahauClient client, Party party)
        {
            string? id = (await AccountAsync(client, party)).Cron;
            return id is null ? null : await EntryAsync<CronEntry>(client, XahauLedgerEntrySelector.Index(id));
        }

        /// <summary>
        /// Waits until the account has no cron left, and gives the <c>Cron</c> transactions of the account, the oldest first.
        /// </summary>
        private static async Task<List<JsonNode>> RunsAsync(IXahauClient client, Party party)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(120);
            while ((await AccountAsync(client, party)).Cron is not null)
            {
                Assert.IsTrue(DateTime.UtcNow < limit, "The cron did not run.");
                await Task.Delay(1000);
            }
            JsonObject history = await XahauStand.CallAsync("account_tx", new JsonObject { ["account"] = party.Address });
            return history["transactions"]!.AsArray()
                .Where(item => item!["tx"]!["TransactionType"]!.GetValue<string>() == "Cron")
                .Select(item => item!)
                .OrderBy(item => item["tx"]!["ledger_index"]!.GetValue<uint>())
                .ToList();
        }

        /// <summary>By how many drops the balance of the account fell in a transaction.</summary>
        private static long PaidByOwner(JsonNode run, Party party)
        {
            foreach (JsonNode? node in run["meta"]!["AffectedNodes"]!.AsArray())
            {
                JsonNode? changed = node!["ModifiedNode"];
                if (changed?["LedgerEntryType"]?.GetValue<string>() != "AccountRoot"
                    || changed["FinalFields"]?["Account"]?.GetValue<string>() != party.Address
                    || changed["PreviousFields"]?["Balance"] is not JsonNode before)
                {
                    continue;
                }
                return long.Parse(before.GetValue<string>()) - long.Parse(changed["FinalFields"]!["Balance"]!.GetValue<string>());
            }
            return 0;
        }
    }
}
