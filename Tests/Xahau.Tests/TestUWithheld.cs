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
        /// The fee depends on the length (<c>Escrow.cpp:473</c>). The pair is a real one, so that it also passes where somebody looks
        /// at it, and it is never the given one, however weak that is.
        /// </summary>
        [TestMethod]
        [DataRow(1, false)]
        [DataRow(32, false)]
        [DataRow(127, false)]
        [DataRow(128, false)]
        [DataRow(1, true)]
        [DataRow(32, true)]
        public async Task TestUFee_IsAskedForAnotherFulfillmentOfTheSameLength(int bytes, bool isZeros)
        {
            PreimageCondition pair = PreimageCondition.FromPreimage(isZeros ? new byte[bytes] : RandomNumberGenerator.GetBytes(bytes));

            JsonObject priced = await PricedAsync(
                "EscrowFinish", $"\"Condition\":\"{pair.Condition}\",\"Fulfillment\":\"{pair.Fulfillment}\"");

            string fulfillment = priced["Fulfillment"]!.GetValue<string>();
            PreimageCondition other = PreimageCondition.FromPreimage(Convert.FromHexString(fulfillment[^(2 * bytes)..]));
            Assert.AreEqual(other.Condition, priced["Condition"]!.GetValue<string>());
            Assert.AreEqual(other.Fulfillment, fulfillment);
            Assert.AreEqual(pair.Fulfillment.Length, fulfillment.Length);
            Assert.AreNotEqual(pair.Fulfillment, fulfillment);
            Assert.AreNotEqual(pair.Condition, other.Condition);
        }

        /// <summary>Everybody knows the empty one, so there is nothing to withhold and no other of its length.</summary>
        [TestMethod]
        public async Task TestUFeeOfAnEmptyPreimage_IsAskedForItself()
        {
            JsonObject given = JsonNode.Parse($"{{{WalletTransactions.Fields["EscrowFinish"]}}}")!.AsObject();

            JsonObject priced = await PricedAsync(
                "EscrowFinish", $"\"Condition\":\"{given["Condition"]}\",\"Fulfillment\":\"{given["Fulfillment"]}\"");

            Assert.AreEqual("A0028000", priced["Fulfillment"]!.GetValue<string>());
            Assert.AreEqual(given["Condition"]!.GetValue<string>(), priced["Condition"]!.GetValue<string>());
        }

        /// <summary>The node reads a length that is written longer than needed, and charges the byte.</summary>
        [TestMethod]
        public async Task TestUFulfillmentWithALongerHeader_KeepsItsLength()
        {
            string condition = PreimageCondition.FromPreimage(new byte[] { 0x2A }).Condition;

            JsonObject priced = await PricedAsync(
                "EscrowFinish", $"\"Condition\":\"{condition}\",\"Fulfillment\":\"A081048081012A\"");

            string fulfillment = priced["Fulfillment"]!.GetValue<string>();
            StringAssert.StartsWith(fulfillment, "A08104808101");
            Assert.AreEqual(14, fulfillment.Length);
            Assert.AreNotEqual("2A", fulfillment[^2..]);
            Assert.AreEqual(
                PreimageCondition.FromPreimage(Convert.FromHexString(fulfillment[^2..])).Condition,
                priced["Condition"]!.GetValue<string>());
        }

        /// <summary>
        /// The owner of a channel prices a transaction with a claim and decides against sending it. Whoever has seen the signature
        /// can give it to the destination, which then can take the money.
        /// </summary>
        [TestMethod]
        public async Task TestUClaim_LeavesWithTheSubmissionOnly()
        {
            JsonObject claim = WalletTransactions.Change(
                WalletTransactions.Valid("PaymentChannelClaim", Key.DerivedAddress), "\"Fee\":null,\"LastLedgerSequence\":120");
            string signature = claim["Signature"]!.GetValue<string>();
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await node.Client.Submit(claim, new XahauWallet(Key, XahauNetwork.Mainnet), XahauSubmitOptions.WithoutRecord)
                .WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, node.Count("submit"));
            AssertOnlySubmitHas(node, signature);
            StringAssert.Contains(node.Sent("fee")["tx_blob"]!.GetValue<string>(), new string('0', signature.Length));
        }

        /// <summary>A hook can wait for a secret too, and only it knows which of these holds one.</summary>
        [TestMethod]
        [DataRow("Invoke", "\"Blob\":\"@\"")]
        [DataRow("Remit", "\"Blob\":\"@\"," + To)]
        [DataRow("Payment", To + ",\"Amount\":\"5\",\"Memos\":[{\"Memo\":{\"MemoType\":\"61\",\"MemoData\":\"@\"}}]")]
        [DataRow("Payment", To + ",\"Amount\":\"5\",\"HookParameters\":[{\"HookParameter\":{\"HookParameterName\":\"61\",\"HookParameterValue\":\"@\"}}]")]
        [DataRow("SetHook", "\"Hooks\":[{\"Hook\":{\"HookHash\":\"" + WalletTransactions.Hash + "\",\"HookParameters\":[{\"HookParameter\":{\"HookParameterName\":\"61\",\"HookParameterValue\":\"@\"}}]}}]")]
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
