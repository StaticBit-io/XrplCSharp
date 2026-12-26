using System;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// What a node learns before the caller has submitted anything. Whoever sees the fulfillment of an escrow can finish it, and
    /// the caller can still decide against sending: because of the fee, or because his record cannot be stored.
    /// </summary>
    [TestClass]
    public class TestUWithheld
    {
        private const string To = "\"Destination\":\"" + WalletTransactions.One + "\"";

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey SecondKey = LedgerKey.FromEntropy(new byte[16], "ed25519");

        [TestMethod]
        [DataRow("submit", 32)]
        [DataRow("submit", 128)]
        [DataRow("wait", 32)]
        [DataRow("multisigned", 32)]
        [DataRow("autofill", 32)]
        [DataRow("too expensive", 32)]
        [DataRow("no record", 32)]
        public async Task TestUFulfillment_LeavesWithTheSubmissionOnly(string way, int bytes)
        {
            byte[] secret = RandomNumberGenerator.GetBytes(bytes);
            PreimageCondition pair = PreimageCondition.FromPreimage(secret);
            EscrowFinish finish = new()
            {
                Account = Key.DerivedAddress,
                Owner = WalletTransactions.One,
                OfferSequence = 5,
                Condition = pair.Condition,
                Fulfillment = pair.Fulfillment,
            };
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            XahauSubmitOptions none = XahauSubmitOptions.WithoutRecord;
            await using LedgerNode node =
                await new LedgerNode(XahauNetwork.Mainnet) { AppliedIn = LedgerNode.Before }.ConnectAsync();

            Task sending = way switch
            {
                "submit" => node.Client.Submit(finish, wallet, none),
                "wait" => node.Client.SubmitAndWait(finish, wallet, none),
                "multisigned" => node.Client.SubmitMultisigned(finish, new[] { new XahauWallet(SecondKey, XahauNetwork.Mainnet) }, none),
                "autofill" => node.Client.Autofill(finish, AutofillOptions.SignedBy(Key)),
                "too expensive" => Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                    () => node.Client.Submit(finish, wallet, none with { MaxFeeDrops = 9 })),
                _ => Assert.ThrowsExactlyAsync<InvalidOperationException>(() => node.Client.Submit(
                    finish, wallet, XahauSubmitOptions.RecordWith((_, _) => throw new InvalidOperationException("The disk is full.")))),
            };
            await sending.WaitAsync(Observed<int>.Limit);

            bool isSubmitted = way is "submit" or "wait" or "multisigned";
            Assert.AreEqual(isSubmitted ? 1 : 0, node.Count("submit"));
            Assert.AreEqual(1, node.Count("fee"), "nobody was asked for the fee");
            AssertOnlySubmitHas(node, Convert.ToHexString(secret));
        }

        /// <summary>
        /// The fee depends on the length (<c>Escrow.cpp:473</c>). The pair is a real one, for bytes of zero, so that it also passes
        /// where somebody looks at it.
        /// </summary>
        [TestMethod]
        [DataRow(1)]
        [DataRow(32)]
        [DataRow(127)]
        [DataRow(128)]
        public async Task TestUFee_IsAskedForAFulfillmentOfTheSameLength(int bytes)
        {
            byte[] secret = RandomNumberGenerator.GetBytes(bytes);
            secret[0] |= 1;
            PreimageCondition pair = PreimageCondition.FromPreimage(secret);
            PreimageCondition open = PreimageCondition.FromPreimage(new byte[bytes]);

            JsonObject priced = await PricedAsync(
                "EscrowFinish", $"\"Condition\":\"{pair.Condition}\",\"Fulfillment\":\"{pair.Fulfillment}\"");

            Assert.AreEqual(open.Condition, priced["Condition"]!.GetValue<string>());
            Assert.AreEqual(open.Fulfillment, priced["Fulfillment"]!.GetValue<string>());
        }

        /// <summary>The node reads a length that is written longer than needed, and charges the byte.</summary>
        [TestMethod]
        public async Task TestUFulfillmentWithALongerHeader_KeepsItsLength()
        {
            string condition = PreimageCondition.FromPreimage(new byte[] { 0x2A }).Condition;

            JsonObject priced = await PricedAsync(
                "EscrowFinish", $"\"Condition\":\"{condition}\",\"Fulfillment\":\"A081048081012A\"");

            Assert.AreEqual("A0810480810100", priced["Fulfillment"]!.GetValue<string>());
            Assert.AreEqual(
                PreimageCondition.FromPreimage(new byte[1]).Condition, priced["Condition"]!.GetValue<string>());
        }

        /// <summary>A hook can wait for a secret too, and only it knows which of these holds one.</summary>
        [TestMethod]
        [DataRow("Invoke", "\"Blob\":\"@\"")]
        [DataRow("Remit", "\"Blob\":\"@\"," + To)]
        [DataRow("Payment", To + ",\"Amount\":\"5\",\"Memos\":[{\"Memo\":{\"MemoType\":\"61\",\"MemoData\":\"@\"}}]")]
        [DataRow("Payment", To + ",\"Amount\":\"5\",\"HookParameters\":[{\"HookParameter\":{\"HookParameterName\":\"61\",\"HookParameterValue\":\"@\"}}]")]
        public async Task TestUWhatOnlyAHookUnderstands_LeavesWithTheSubmissionOnly(string type, string fields)
        {
            string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            JsonObject transaction = JsonNode.Parse(
                $"{{\"TransactionType\":\"{type}\",\"Account\":\"{Key.DerivedAddress}\","
                + fields.Replace("@", secret, StringComparison.Ordinal) + "}")!.AsObject();
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await node.Client.Submit(transaction, new XahauWallet(Key, XahauNetwork.Mainnet), XahauSubmitOptions.WithoutRecord)
                .WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, node.Count("submit"));
            AssertOnlySubmitHas(node, secret);
            // As many bytes as there will be: that is what the node charges.
            string priced = node.Sent("fee")["tx_blob"]!.GetValue<string>();
            StringAssert.Contains(priced, new string('0', secret.Length));
        }

        /// <summary>Logs print records, and whoever has the bytes can submit them.</summary>
        [TestMethod]
        public void TestUSignature_IsPrintedWithoutItsBytes()
        {
            XahauSignature signed = new XahauWallet(Key, XahauNetwork.Mainnet)
                .Sign(WalletTransactions.Make("Payment", Key.DerivedAddress, To + ",\"Amount\":\"5\""));

            StringAssert.Contains(signed.ToString(), signed.Hash);
            Assert.IsFalse(signed.ToString().Contains(signed.Blob, StringComparison.Ordinal));
        }

        /// <summary>The transaction that the node is asked to price.</summary>
        private static async Task<JsonObject> PricedAsync(string type, string fields)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject transaction = WalletTransactions.Make(
                type, Key.DerivedAddress, $"\"Fee\":null,\"LastLedgerSequence\":120,\"Owner\":\"{WalletTransactions.One}\",\"OfferSequence\":5,{fields}");
            await node.Client.Autofill(transaction, AutofillOptions.SignedBy(Key)).WaitAsync(Observed<int>.Limit);
            return XahauBinary.Decode(node.Sent("fee")["tx_blob"]!.GetValue<string>(), out _)!;
        }

        private static void AssertOnlySubmitHas(LedgerNode node, string secret)
        {
            foreach (NodeRequest request in node.Received)
            {
                Assert.AreEqual(
                    request.Command == "submit", request.Text.Contains(secret, StringComparison.OrdinalIgnoreCase), request.Command);
            }
        }
    }
}
