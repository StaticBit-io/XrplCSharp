using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// Whatever way a transaction takes out of the client: one that must not be sent does not arrive. The node records all it
    /// gets.
    /// </summary>
    [TestClass]
    public class TestUOutgoingCheck
    {
        private const string PaymentFields = "\"Destination\":\"" + WalletTransactions.One + "\",\"Amount\":\"5\",\"LastLedgerSequence\":110";

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey SecondKey =
            LedgerKey.FromEntropy(Enumerable.Repeat((byte)9, 16).ToArray(), "ed25519");

        private const string AllWays = "submit blob,wait blob,submit signature,submit transaction,wait transaction,multisigned,request object,"
            + "request json,request json lower case,request submit_multisigned,request inject";

        public static IEnumerable<object?[]> Ways()
        {
            foreach (string way in AllWays.Split(','))
            {
                foreach (long? id in new long?[] { 21337, null, 21338, 12345 })
                    yield return new object?[] { way, id };
            }
        }

        [TestMethod]
        [DynamicData(nameof(Ways))]
        public async Task TestUNetwork_IsCheckedOnEveryWay(string way, long? id)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet) { AppliedIn = LedgerNode.Before + 1 }.ConnectAsync();
            // Autofill gives a transaction without a network that of the client.
            bool fillsIn = way is "submit transaction" or "wait transaction" or "multisigned";
            if (id == 21337 || (id is null && fillsIn))
            {
                await SendAsync(node.Client, way, id).WaitAsync(Observed<int>.Limit);
                Assert.AreEqual(1, node.Received.Count(request => request.Command.StartsWith("submit", StringComparison.Ordinal)
                    || request.Command == "inject"));
                return;
            }

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => SendAsync(node.Client, way, id).WaitAsync(Observed<int>.Limit));

            Assert.AreEqual(id is null ? XahauRefusalReason.MissingNetwork : XahauRefusalReason.OtherNetwork, refused.Reason);
            Assert.AreEqual("NetworkID", refused.Path);
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        [DataRow("submit")]
        [DataRow("wait")]
        [DataRow("multisigned")]
        public async Task TestUWalletOfAnotherNetwork_IsRefusedBeforeAnything(string way)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Testnet).ConnectAsync();
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            JsonObject payment = Payment(null);

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(() => way switch
            {
                "submit" => node.Client.Submit(payment, wallet),
                "wait" => (Task)node.Client.SubmitAndWait(payment, wallet),
                _ => node.Client.SubmitMultisigned(payment, new[] { new XahauWallet(SecondKey, XahauNetwork.Testnet), wallet }),
            });

            Assert.AreEqual(XahauRefusalReason.OtherNetwork, refused.Reason);
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>What nobody can read or what the node does not take, as bytes that somebody else made.</summary>
        [TestMethod]
        public async Task TestUBytesThatCannotBeChecked_AreNotSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            string good = Signed(21337);
            // The Sequence before the NetworkID: the node reads that too, and gives it the id of the usual order.
            const string inOrder = "21000053592400000007";
            StringAssert.Contains(good, inOrder);
            string swapped = good.Replace(inOrder, "24000000072100005359", StringComparison.Ordinal);
            Dictionary<string, string> refused = new()
            {
                ["empty"] = "",
                ["no hex"] = "xyz",
                ["half a byte"] = good[..^1],
                ["cut"] = good[..^10],
                ["something after it"] = good + "00",
                ["blank"] = " " + good,
                ["another order"] = swapped,
                ["a type of a later release"] = "12FFFE" + good[6..],
                ["a flag it does not have"] = Raw("\"Flags\":1"),
                ["AccountDelete"] = Raw("\"TransactionType\":\"AccountDelete\",\"Amount\":null"),
                ["EmitDetails"] = Raw(
                    $$"""
                    "EmitDetails":{"EmitGeneration":1,"EmitBurden":"0000000000000001","EmitParentTxnID":"{{WalletTransactions.Hash}}",
                    "EmitNonce":"{{WalletTransactions.Hash}}","EmitHookHash":"{{WalletTransactions.Hash}}"}
                    """),
            };
            foreach ((string kind, string blob) in refused)
            {
                await AssertRefusedAsync(() => node.Client.Submit(blob), kind);
                await AssertRefusedAsync(() => node.Client.SubmitAndWait(blob), kind);
                await AssertRefusedAsync(() => node.Client.Request<JsonElement>(new SubmitRequest { TxBlob = blob }), kind);
                await AssertRefusedAsync(
                    () => node.Client.Request<JsonElement>("submit", new JsonObject { ["tx_blob"] = blob }), kind);
            }
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The node would sign with a secret, make a transaction itself, or read something that was not checked.</summary>
        [TestMethod]
        public async Task TestUOtherFormsOfSubmit_AreNotSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            string blob = $"\"tx_blob\":\"{Signed(21337)}\"";
            string signed = Decoded(Signed(21337)).ToJsonString();
            string together = Together(21337).ToJsonString();
            const string secret = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";
            (string Command, string Members)[] refused =
            {
                ("submit", ""),
                ("submit", $"\"tx_json\":{signed}"),
                ("submit", $"\"tx_json\":{signed},\"secret\":\"{secret}\""),
                ("submit", $"\"tx_json\":{signed},\"seed\":\"{secret}\",\"key_type\":\"secp256k1\""),
                ("submit", $"\"tx_json\":{signed},\"Secret\":\"{secret}\""),
                ("submit", $"{blob},\"secret\":\"{secret}\""),
                ("submit", $"{blob},\"{secret}\":1"),
                ("submit", $"{blob},\"tx_json\":{signed}"),
                ("submit", $"{blob},\"Tx_Blob\":\"{Signed(21338)}\""),
                ("submit", $"\"TX_BLOB\":\"{Signed(21337)}\""),
                ("submit", $"{blob},\"fail_hard\":\"false\""),
                ("submit", "\"tx_blob\":5"),
                ("submit", "\"tx_blob\":null"),
                ("submit", $"\"tx_blob\":{signed}"),
                ("submit", "\"manifest\":\"00\""),
                ("submit", "\"tx\":\"{}\",\"sig\":\"00\""),
                ("Submit", blob),
                ("SUBMIT", $"\"tx_json\":{signed},\"secret\":\"{secret}\""),
                (" submit", blob),
                ("submit ", blob),
                ("Submit_Multisigned", $"\"tx_json\":{together}"),
                ("submit_multisigned", blob),
                ("submit_multisigned", $"\"tx_json\":{signed}"),
                ("submit_multisigned", $"\"tx_json\":\"{Signed(21337)}\""),
                ("submit_multisigned", $"\"tx_json\":{together},\"secret\":\"{secret}\""),
                ("INJECT", blob),
            };
            foreach ((string command, string members) in refused)
            {
                Exception error = await AssertRefusedAsync(
                    () => node.Client.Request<JsonElement>(command, JsonNode.Parse("{" + members + "}")!.AsObject()),
                    $"{command} {members}");
                Assert.IsFalse(error.ToString().Contains(secret, StringComparison.Ordinal), "a secret is in the message");
            }
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>A value of a request written by hand can wrap any object, which its JSON nodes do not show.</summary>
        [TestMethod]
        public async Task TestUWrappedValues_AreCheckedAsTheyAreSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject other = new() { ["tx_blob"] = JsonValue.Create(new Changing(Signed(21338))) };

            await AssertRefusedAsync(() => node.Client.Request<JsonElement>("submit", other), "wrapped");
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The object gives another transaction the second time it is written.</summary>
        [TestMethod]
        public void TestUCheckedRequest_IsWhatIsSent()
        {
            Changing value = new(Signed(21337), Signed(21338));
            JsonObject request = new()
            {
                ["command"] = "submit",
                ["tx_blob"] = JsonValue.Create(value),
                ["fail_hard"] = true,
                ["api_version"] = 2,
            };

            OutgoingRequest.Check(request, XahauNetwork.Mainnet);

            string expected = $$"""{"command":"submit","tx_blob":"{{Signed(21337)}}","fail_hard":true,"api_version":2}""";
            Assert.AreEqual(expected, request.ToJsonString());
            Assert.AreEqual(expected, request.ToJsonString());
        }

        /// <summary>Nobody signs it with a wallet, and it is still sent, but only in the one form that the node takes.</summary>
        [TestMethod]
        public async Task TestUSetManifest_IsRelayedForTheRightNetwork()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            string blob = Manifest("");

            XahauSubmitResult sent = await node.Client.Submit(blob).WaitAsync(Observed<int>.Limit);

            Assert.IsNull(sent.Pending.LastLedgerSequence);
            Assert.AreEqual(blob, node.Sent("submit")["tx_blob"]!.GetValue<string>());
        }

        [TestMethod]
        [DataRow("\"NetworkID\":21338", XahauRefusalReason.OtherNetwork, "NetworkID")]
        [DataRow("\"NetworkID\":null", XahauRefusalReason.MissingNetwork, "NetworkID")]
        [DataRow("\"Sequence\":1", XahauRefusalReason.Rule, "Sequence")]
        [DataRow("\"SigningPubKey\":\"" + WalletTransactions.Key + "\"", XahauRefusalReason.Rule, "SigningPubKey")]
        [DataRow("\"TxnSignature\":\"AB\"", XahauRefusalReason.Rule, "TxnSignature")]
        [DataRow("\"TxnSignature\":null", XahauRefusalReason.Field, "TxnSignature")]
        [DataRow("\"LastLedgerSequence\":5", XahauRefusalReason.Field, "LastLedgerSequence")]
        [DataRow("\"Account\":\"" + WalletTransactions.Two + "\"", XahauRefusalReason.Rule, "Account")]
        public async Task TestUSetManifest_InAnotherFormIsNotSent(string change, XahauRefusalReason reason, string path)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => node.Client.Submit(Manifest(change)));

            Assert.AreEqual(reason, refused.Reason, refused.Message);
            Assert.AreEqual(path, refused.Path);
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>Every type that the wallet signs gets through, with one signature and with several.</summary>
        [TestMethod]
        public void TestUEveryType_IsLetThrough()
        {
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            XahauWallet second = new(SecondKey, XahauNetwork.Mainnet);
            foreach (string type in WalletTransactions.Fields.Keys)
            {
                string alone = wallet.Sign(WalletTransactions.Valid(type, Key.DerivedAddress)).Blob;
                OutgoingCheck.Verify(alone, XahauNetwork.Mainnet);
                OutgoingCheck.Verify(alone.ToLowerInvariant(), XahauNetwork.Mainnet);

                string together = XahauWallet.Combine(second.SignFor(WalletTransactions.Valid(type, Key.DerivedAddress)).Blob).Blob;
                OutgoingCheck.Verify(together, XahauNetwork.Mainnet);
                OutgoingCheck.Verify(Decoded(together).ToJsonString(), XahauNetwork.Mainnet);
            }
        }

        private static async Task<Exception> AssertRefusedAsync(Func<Task> send, string message)
        {
            Exception error = await Assert.ThrowsAsync<Exception>(() => send().WaitAsync(Observed<int>.Limit), message);
            Assert.IsTrue(error is XahauTransactionException or ArgumentException, $"{message}: {error}");
            return error;
        }

        private static Task SendAsync(IXahauClient client, string way, long? id)
        {
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            XahauWallet second = new(SecondKey, XahauNetwork.Mainnet);
            switch (way)
            {
                case "submit blob":
                    return client.Submit(Signed(id));
                case "wait blob":
                    return client.SubmitAndWait(Signed(id));
                case "submit signature":
                    string blob = Signed(id);
                    return client.Submit(new XahauSignature(blob, XahauBinary.TransactionHash(blob)!));
                case "submit transaction":
                    return client.Submit(new TypedTransaction(Payment(id), XahauTransactionType.Payment), wallet);
                case "wait transaction":
                    return client.SubmitAndWait(WalletTransactions.Dictionary(Payment(id)), wallet);
                case "multisigned":
                    return client.SubmitMultisigned(Payment(id), new[] { second });
                case "request object":
                    return client.Request<SubmitResponse>(new SubmitRequest { TxBlob = Signed(id) });
                case "request json":
                    return client.Request<JsonElement>("submit", new JsonObject { ["tx_blob"] = Signed(id) });
                case "request json lower case":
                    return client.Request<JsonElement>("submit", new JsonObject { ["tx_blob"] = Signed(id).ToLowerInvariant() });
                case "request submit_multisigned":
                    return client.Request<JsonElement>("submit_multisigned", new JsonObject { ["tx_json"] = Together(id) });
                case "request inject":
                    return client.Request<JsonElement>("inject", new JsonObject { ["tx_blob"] = Signed(id) });
                default:
                    throw new ArgumentOutOfRangeException(nameof(way), way, null);
            }
        }

        private static JsonObject Payment(long? id) => WalletTransactions.Make(
            "Payment", Key.DerivedAddress, PaymentFields + ",\"NetworkID\":" + (id?.ToString() ?? "null"));

        /// <summary>A payment that is signed for a network, or for none.</summary>
        private static string Signed(long? id) => id switch
        {
            21337 => new XahauWallet(Key, XahauNetwork.Mainnet).Sign(Payment(id)).Blob,
            21338 => new XahauWallet(Key, XahauNetwork.Testnet).Sign(Payment(id)).Blob,
            null => Raw("\"NetworkID\":null"),
            _ => new XahauWallet(Key, XahauNetwork.Custom((uint)id, isTest: false)).Sign(Payment(id)).Blob,
        };

        /// <summary>The bytes of a payment with other fields, which no wallet would sign.</summary>
        private static string Raw(string change)
        {
            JsonObject transaction = WalletTransactions.Change(Payment(21337), change);
            transaction["SigningPubKey"] = Key.PublicKey;
            transaction["TxnSignature"] = "3044" + new string('1', 136);
            return XahauBinary.Encode(transaction);
        }

        /// <summary>A payment as JSON with the signature of one of several signers.</summary>
        private static JsonObject Together(long? id)
        {
            JsonObject payment = Payment(id);
            payment["SigningPubKey"] = "";
            payment["Signers"] = new JsonArray(new JsonObject
            {
                ["Signer"] = new JsonObject
                {
                    ["Account"] = SecondKey.DerivedAddress,
                    ["SigningPubKey"] = SecondKey.PublicKey,
                    ["TxnSignature"] = new string('1', 128),
                },
            });
            return payment;
        }

        private static string Manifest(string change)
        {
            JsonObject transaction = JsonNode.Parse($$$"""
                {"TransactionType":"SetManifest","Account":"{{{Key.DerivedAddress}}}","Fee":"2650","Sequence":0,"NetworkID":21337,
                 "SigningPubKey":"","TxnSignature":"","Manifest":{"Sequence":1,"PublicKey":"{{{Key.PublicKey}}}",
                 "SigningPubKey":"{{{SecondKey.PublicKey}}}","Signature":"AB","MasterSignature":"CD","Domain":"6578616D706C652E636F6D"}}
                """)!.AsObject();
            return XahauBinary.Encode(WalletTransactions.Change(transaction, change));
        }

        private static JsonObject Decoded(string blob) => XahauBinary.Decode(blob, out _)!;

        /// <summary>A value that is written as one text after another.</summary>
        [JsonConverter(typeof(ChangingConverter))]
        private sealed class Changing(params string[] texts)
        {
            private int _next;

            internal string Next() => texts[Math.Min(_next++, texts.Length - 1)];
        }

        private sealed class ChangingConverter : JsonConverter<Changing>
        {
            public override Changing Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
                => throw new NotSupportedException();

            public override void Write(Utf8JsonWriter writer, Changing value, JsonSerializerOptions options)
                => writer.WriteStringValue(value.Next());
        }
    }
}
