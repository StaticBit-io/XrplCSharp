using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests.Integration
{
    /// <summary>The stand accepts the proofs made for it, and refuses a wrong one for the reason that is wrong with it.</summary>
    [TestClass]
    public class TestIXpopFixtures
    {
        private const uint StandNetworkId = 21337;
        private const uint InnerSequence = 7;

        // Any address will do: an account named as a regular key does not have to exist.
        private const string RegularKey = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        public async Task TestIImport_OfACreatedProofSetsTheRegularKey()
        {
            TestAccount account = await XahauStand.FundAsync(20_000_000);

            JsonNode result = await ImportAsync(account, XpopFixtures.Create(Inner(account, StandNetworkId), "tesSUCCESS"));

            await AssertResultAsync(result, "tesSUCCESS", null);
            JsonNode root = await XahauStand.AccountAsync(account.Address);
            Assert.AreEqual(RegularKey, root["RegularKey"]!.GetValue<string>());
            Assert.AreEqual(InnerSequence, root["ImportSequence"]!.GetValue<uint>());
        }

        [TestMethod]
        public async Task TestIImport_WithAnExpiredListIsRefusedForItsDate()
        {
            TestAccount account = await XahauStand.FundAsync(20_000_000);
            JsonObject inner = Inner(account, StandNetworkId);

            JsonNode expired = await ImportAsync(
                account, XpopFixtures.Create(inner, "tesSUCCESS", DateTimeOffset.UtcNow.AddDays(-1)));
            // Nearly every check of a proof gives this code, so the log has to tell them apart.
            await AssertResultAsync(expired, "temMALFORMED", "Import: unl blob expired");

            // The same proof with another date passes, so nothing else was wrong with it.
            JsonNode valid = await ImportAsync(
                account, XpopFixtures.Create(inner, "tesSUCCESS", DateTimeOffset.UtcNow.AddDays(1)));
            await AssertResultAsync(valid, "tesSUCCESS", null);
        }

        [TestMethod]
        public async Task TestIImport_ForAnotherNetworkIsRefused()
        {
            TestAccount account = await XahauStand.FundAsync(20_000_000);

            JsonNode result = await ImportAsync(account, XpopFixtures.Create(Inner(account, StandNetworkId + 1), "tesSUCCESS"));

            await AssertResultAsync(result, "telWRONG_NETWORK", "Import: Wrong network ID for OperationLimit");
        }

        /// <summary>A transaction of the XRP Ledger. Its network id is 0, which a transaction must not name.</summary>
        private static JsonObject Inner(TestAccount account, uint operationLimit) => XpopFixtures.Sign(
            new JsonObject
            {
                ["TransactionType"] = "SetRegularKey",
                ["Account"] = account.Address,
                ["RegularKey"] = RegularKey,
                ["Sequence"] = InnerSequence,
                ["Fee"] = "12",
                ["OperationLimit"] = operationLimit,
            },
            account.Secret);

        private static Task<JsonNode> ImportAsync(TestAccount account, string blob) => XahauStand.SubmitAsync(
            new JsonObject { ["TransactionType"] = "Import", ["Account"] = account.Address, ["Blob"] = blob },
            account.Secret);

        /// <summary>Checks the result and, where the log of the node can be read, the reason in it.</summary>
        private static async Task AssertResultAsync(JsonNode result, string engineResult, string? reason)
        {
            // The result first: a log that cannot be read must not hide what the node answered.
            Assert.AreEqual(engineResult, result["engine_result"]!.GetValue<string>(), result["tx_json"]!["hash"]!.GetValue<string>());
            if (reason == null)
                return;

            // Null means out of reach. A log that was read and lacks the hash is an empty text and fails here.
            string? log = await XahauStand.LogAsync(result["tx_json"]!["hash"]!.GetValue<string>());
            if (log != null)
                StringAssert.Contains(log, reason);
        }
    }
}
