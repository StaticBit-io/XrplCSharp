using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests.Integration
{
    /// <summary>The node takes what the wallet signs. The stand runs with the id of mainnet.</summary>
    [TestClass]
    public class TestIXahauWallet
    {
        [TestMethod]
        public async Task TestIPayment_SignedByTheWalletIsAccepted()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(5_000_000);
            using LedgerKey key = LedgerKey.FromSeed(sender.Secret);
            XahauWallet wallet = new XahauWallet(key, XahauNetwork.Mainnet);
            Assert.AreEqual(sender.Address, wallet.Account);

            XahauSignature signed = wallet.Sign(await PaymentAsync(sender, receiver.Address));
            JsonNode result = await XahauStand.SubmitBlobAsync(signed.Blob);

            await AssertPaidAsync(result, signed, receiver);
        }

        [TestMethod]
        public async Task TestIMultisignedPayment_CombinedFromPartsIsAccepted()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(5_000_000);
            using LedgerKey master = LedgerKey.FromSeed(sender.Secret);
            // The signers need no account in the ledger.
            using LedgerKey first = LedgerKey.FromEntropy(new byte[16], "ed25519");
            using LedgerKey second = LedgerKey.FromEntropy(new byte[16], "secp256k1");
            JsonObject list = await CommonAsync(sender, "SignerListSet");
            list["SignerQuorum"] = 2;
            list["SignerEntries"] = new JsonArray(Entry(first), Entry(second));
            JsonNode listed = await XahauStand.SubmitBlobAsync(new XahauWallet(master, XahauNetwork.Mainnet).Sign(list).Blob);
            Assert.AreEqual("tesSUCCESS", listed["engine_result"]!.GetValue<string>(), listed.ToJsonString());

            JsonObject payment = await PaymentAsync(sender, receiver.Address);
            List<string> parts = new List<string>();
            foreach (LedgerKey key in new[] { first, second })
                parts.Add(new XahauWallet(key, XahauNetwork.Mainnet).SignFor(payment).Blob);
            XahauSignature signed = XahauWallet.Combine(parts.ToArray());
            JsonNode result = await XahauStand.SubmitBlobAsync(signed.Blob);

            await AssertPaidAsync(result, signed, receiver);
        }

        private static async Task AssertPaidAsync(JsonNode result, XahauSignature signed, TestAccount receiver)
        {
            Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>(), result.ToJsonString());
            Assert.IsTrue(result["validated"]!.GetValue<bool>());
            Assert.AreEqual(result["tx_json"]!["hash"]!.GetValue<string>(), signed.Hash);
            Assert.AreEqual("6000000", (await XahauStand.AccountAsync(receiver.Address))["Balance"]!.GetValue<string>());
        }

        private static JsonNode Entry(LedgerKey key) => new JsonObject
        {
            ["SignerEntry"] = new JsonObject { ["Account"] = key.DerivedAddress, ["SignerWeight"] = 1 },
        };

        private static async Task<JsonObject> PaymentAsync(TestAccount sender, string destination)
        {
            JsonObject payment = await CommonAsync(sender, "Payment");
            payment["Destination"] = destination;
            payment["Amount"] = "1000000";
            payment["DestinationTag"] = 7;
            return payment;
        }

        private static async Task<JsonObject> CommonAsync(TestAccount sender, string type)
        {
            uint sequence = uint.Parse(
                (await XahauStand.AccountAsync(sender.Address))["Sequence"]!.ToJsonString(), CultureInfo.InvariantCulture);
            return new JsonObject
            {
                ["TransactionType"] = type,
                ["Account"] = sender.Address,
                ["Fee"] = "10000",
                ["Sequence"] = sequence,
                ["NetworkID"] = 21337,
            };
        }
    }
}
