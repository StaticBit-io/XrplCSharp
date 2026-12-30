using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec.Hashing;

namespace Xahau.Tests.Integration
{
    /// <summary>The test hooks can be installed and do what they are for.</summary>
    [TestClass]
    public class TestIHookFixtures
    {
        private const int Rollback = 2;
        private const int Accept = 3;

        [TestMethod]
        public async Task TestIHookValidate_AcceptsAllThree()
        {
            foreach (HookFixture hook in new[] { HookFixture.Accept, HookFixture.Reject, HookFixture.State })
            {
                JsonObject answer = await XahauStand.CallAsync(
                    "hook_validate", new JsonObject { ["code"] = Convert.ToHexString(hook.Code) });
                Assert.IsTrue(answer["valid"]?.GetValue<bool>() == true, $"{hook.Name}: {answer.ToJsonString()}");
            }
        }

        [TestMethod]
        public async Task TestIAccept_RunsAndLetsThePaymentThrough()
        {
            (TestAccount sender, TestAccount hooked) = await AccountsAsync(HookFixture.Accept);

            JsonNode result = await XahauStand.SubmitAsync(Payment(sender, hooked), sender.Secret);

            Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>());
            AssertExecution(result, hooked, HookFixture.Accept, Accept, "");
        }

        [TestMethod]
        public async Task TestIReject_RefusesThePaymentWithItsText()
        {
            (TestAccount sender, TestAccount hooked) = await AccountsAsync(HookFixture.Reject);
            string before = (await XahauStand.AccountAsync(hooked.Address))["Balance"]!.GetValue<string>();

            JsonNode result = await XahauStand.SubmitAsync(Payment(sender, hooked), sender.Secret);

            Assert.AreEqual("tecHOOK_REJECTED", result["engine_result"]!.GetValue<string>());
            Assert.IsTrue(result["validated"]!.GetValue<bool>());
            AssertExecution(result, hooked, HookFixture.Reject, Rollback, "refused by test hook");
            Assert.AreEqual(before, (await XahauStand.AccountAsync(hooked.Address))["Balance"]!.GetValue<string>());
        }

        [TestMethod]
        public async Task TestIState_WritesOneEntryPerPaymentUnderTheKeyInK()
        {
            (TestAccount sender, TestAccount hooked) = await AccountsAsync(HookFixture.State);
            byte[] shortKey = "a"u8.ToArray();
            byte[] fullKey = Enumerable.Range(1, 32).Select(number => (byte)number).ToArray();

            foreach (byte[] key in new[] { shortKey, fullKey })
            {
                JsonObject payment = Payment(sender, hooked);
                payment["HookParameters"] = HookFixtures.StateKey(key);
                JsonNode result = await XahauStand.SubmitAsync(payment, sender.Secret);
                Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>(), result.ToJsonString());
                AssertExecution(result, hooked, HookFixture.State, Accept, "");
            }

            JsonNode withoutKey = await XahauStand.SubmitAsync(Payment(sender, hooked), sender.Secret);
            Assert.AreEqual("tecHOOK_REJECTED", withoutKey["engine_result"]!.GetValue<string>());
            AssertExecution(withoutKey, hooked, HookFixture.State, Rollback, "no usable parameter K");

            JsonObject answer = await XahauStand.CallAsync("account_namespace", new JsonObject
            {
                ["account"] = hooked.Address,
                ["namespace_id"] = HookFixtures.Namespace,
                ["ledger_index"] = "validated",
            });
            List<string> entries = answer["namespace_entries"]!.AsArray()
                .Select(entry => $"{entry!["HookStateKey"]!.GetValue<string>()}={entry["HookStateData"]!.GetValue<string>()}")
                .ToList();
            CollectionAssert.AreEquivalent(
                new[]
                {
                    $"{new string('0', 62)}61=61",
                    $"{Convert.ToHexString(fullKey)}={Convert.ToHexString(fullKey)}",
                },
                entries,
                answer.ToJsonString());
        }

        private static async Task<(TestAccount Sender, TestAccount Hooked)> AccountsAsync(HookFixture hook)
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, hook);
            return (accounts[0], accounts[1]);
        }

        private static JsonObject Payment(TestAccount sender, TestAccount receiver) => new JsonObject
        {
            ["TransactionType"] = "Payment",
            ["Account"] = sender.Address,
            ["Destination"] = receiver.Address,
            ["Amount"] = "1",
        };

        private static void AssertExecution(JsonNode result, TestAccount hooked, HookFixture hook, int hookResult, string text)
        {
            JsonNode execution = result["meta"]!["HookExecutions"]!.AsArray().Single()!["HookExecution"]!;
            Assert.AreEqual(hooked.Address, execution["HookAccount"]!.GetValue<string>());
            Assert.AreEqual(Convert.ToHexString(Sha512.Half(hook.Code)), execution["HookHash"]!.GetValue<string>());
            Assert.AreEqual(hookResult, execution["HookResult"]!.GetValue<int>());
            Assert.AreEqual(
                text, Encoding.UTF8.GetString(Convert.FromHexString(execution["HookReturnString"]!.GetValue<string>())));
        }
    }
}
