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
                "submit" => node.Client.Submit(payment, wallet, XahauSubmitOptions.WithoutRecord),
                "wait" => (Task)node.Client.SubmitAndWait(payment, wallet, XahauSubmitOptions.WithoutRecord),
                _ => node.Client.SubmitMultisigned(payment, new[] { new XahauWallet(SecondKey, XahauNetwork.Testnet), wallet }, XahauSubmitOptions.WithoutRecord),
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
                await AssertRefusedAsync(() => node.Client.Submit(blob, XahauSubmitOptions.WithoutRecord), kind);
                await AssertRefusedAsync(() => node.Client.SubmitAndWait(blob, XahauSubmitOptions.WithoutRecord), kind);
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

        /// <summary>
        /// Something between the client and the node may be less exact about the name of a command than the checks here are.
        /// </summary>
        [TestMethod]
        [DataRow("Submit")]
        [DataRow("submit\n")]
        [DataRow("SIMULATE")]
        [DataRow("simulate ")]
        [DataRow("Fee")]
        [DataRow("\tfee")]
        [DataRow("server-info")]
        [DataRow("s\u0456gn")]
        [DataRow("server_info\u0000")]
        public async Task TestUCommandInAnotherSpelling_IsNotSent(string command)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => node.Client.Request<JsonElement>(command).WaitAsync(Observed<int>.Limit));

            await node.AssertNothingArrivedAsync();
        }

        /// <summary>No request takes a secret to a node, whatever the command and however deep it is.</summary>
        [TestMethod]
        [DataRow("sign", "")]
        [DataRow("sign_for", "")]
        [DataRow("channel_authorize", "")]
        [DataRow("wallet_propose", "")]
        [DataRow("validation_create", "")]
        [DataRow("sign", "\"tx_json\":{},\"secret\":\"@\"")]
        [DataRow("account_info", "\"secret\":\"@\"")]
        [DataRow("account_info", "\"Secret\":\"@\"")]
        [DataRow("account_info", "\"seed\":\"@\",\"key_type\":\"secp256k1\"")]
        [DataRow("account_info", "\"seed_hex\":\"@\"")]
        [DataRow("account_info", "\"seedHex\":\"@\"")]
        [DataRow("account_info", "\"passphrase\":\"@\"")]
        [DataRow("account_info", "\"private_key\":\"@\"")]
        [DataRow("account_info", "\"PrivateKey\":\"@\"")]
        [DataRow("account_info", "\"master_seed\":\"@\"")]
        [DataRow("account_info", "\"validation_private_key\":\"@\"")]
        [DataRow("account_info", "\"a\":[{\"b\":{\"secret\":{\"c\":\"@\"}}}]")]
        [DataRow("no_such_command", "\"a\":[{\"b\":{\"seed\":\"@\"}}]")]
        [DataRow("account_info", "\"api_version\":{\"a\":\"@\"}")]
        [DataRow("simulate", "\"tx_json\":{\"password\":\"x\"}")]
        [DataRow("ping", "\"data\":{\"admin_password\":\"x\"}")]
        [DataRow("ping", "\"private_key_hex\":\"x\"")]
        [DataRow("subscribe", "\"url_password\":\"x\"")]
        [DataRow("account_info", "\"account\":\"@\"")]
        [DataRow("account_info", "\"account\":\" @\\n\"")]
        [DataRow("account_info", "\"account\":\"sEdTM1uX8pu2do5XvTnutH6HsouMaM2\"")]
        [DataRow("ping", "\"a\":[{\"b\":[\"@\"]}]")]
        [DataRow("ping", "\"@\":1")]
        [DataRow("simulate", "\"tx_json\":{\"TransactionType\":\"Payment\",\"Destination\":\"@\"}")]
        public async Task TestUSecret_IsNotSent(string command, string members)
        {
            const string secret = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject parameters = JsonNode.Parse("{" + members.Replace("@", secret, StringComparison.Ordinal) + "}")!.AsObject();

            ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => node.Client.Request<JsonElement>(command, parameters).WaitAsync(Observed<int>.Limit));

            foreach (string hidden in new[] { secret, "sEdTM1uX8pu2do5XvTnutH6HsouMaM2" })
                Assert.IsFalse(refused.ToString().Contains(hidden, StringComparison.Ordinal));
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The node would call this address with the password in it, and everybody on the way reads it.</summary>
        [TestMethod]
        [DataRow("subscribe", "\"url\":\"https://user:hidden@host/x\"")]
        [DataRow("subscribe", "\"url\":\"https://hidden@host/x\"")]
        [DataRow("ping", "\"a\":[{\"b\":\"wss://user:hid/den@host\"}]")]
        [DataRow("ping", "\"https://user:hidden@host\":1")]
        public async Task TestUAddressWithALogin_IsNotSent(string command, string members)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => node.Client.Request<JsonElement>(command, JsonNode.Parse("{" + members + "}")!.AsObject())
                    .WaitAsync(Observed<int>.Limit));

            Assert.IsFalse(refused.ToString().Contains("hid", StringComparison.Ordinal), refused.Message);
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        public async Task TestUAddressWithoutALogin_IsSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await node.Client.Request<JsonElement>("subscribe", new JsonObject { ["url"] = "https://host:8080/a?b=c%40d" })
                .WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, node.Count("subscribe"));
        }

        /// <summary>A text that only looks like a seed is none: the checksum decides.</summary>
        [TestMethod]
        public async Task TestUTextLikeASeed_IsSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await node.Client.Request<JsonElement>("random", new JsonObject { ["a"] = "snoPBrXtMeMyMHUVTgbuqAfg1SUTc" })
                .WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, node.Count("random"));
        }

        [TestMethod]
        public async Task TestUTypedRequestWithASeedForAnAccount_IsNotSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await Assert.ThrowsExactlyAsync<ArgumentException>(() => node.Client.Request<JsonElement>(
                new AccountInfoRequest { Account = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb" }).WaitAsync(Observed<int>.Limit));

            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The version is a number that the node knows. Any other value would leave without having been looked at.</summary>
        [TestMethod]
        [DataRow("{\"a\":\"b\"}")]
        [DataRow("[2]")]
        [DataRow("\"2\"")]
        [DataRow("2.5")]
        [DataRow("-1")]
        [DataRow("0")]
        [DataRow("3")]
        [DataRow("true")]
        [DataRow("null")]
        public async Task TestUVersionThatIsNone_IsNotSent(string version)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            (string Command, string Members)[] requests =
            {
                ("ping", string.Empty),
                ("submit", $"\"tx_blob\":\"{Signed(21337)}\","),
                ("submit_multisigned", $"\"tx_json\":{Together(21337).ToJsonString()},"),
            };
            foreach ((string command, string members) in requests)
            {
                JsonObject parameters = JsonNode.Parse($"{{{members}\"api_version\":{version}}}")!.AsObject();
                await Assert.ThrowsExactlyAsync<ArgumentException>(
                    () => node.Client.Request<JsonElement>(command, parameters).WaitAsync(Observed<int>.Limit), command);
            }
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>
        /// <c>fee</c> and <c>simulate</c> submit nothing, but whoever gets a signed transaction can. So one of another network
        /// does not leave, and neither do bytes that nobody can read here.
        /// </summary>
        [TestMethod]
        public async Task TestUTransactionThatIsOnlyAskedAbout_IsForThisNetwork()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject unsigned = Payment(21338);
            Func<Task>[] refused =
            {
                () => node.Client.Request<JsonElement>(new FeeRequest { TxBlob = Signed(21338) }),
                () => node.Client.Request<JsonElement>(new FeeRequest { TxBlob = Signed(21338).ToLowerInvariant() }),
                () => node.Client.Request<JsonElement>(new FeeRequest { TxBlob = "1200FF" }),
                () => node.Client.Request<JsonElement>(new FeeRequest { TxBlob = "120000" }),
                // One of the XRP Ledger's main network names none, and it is valid there.
                () => node.Client.Request<JsonElement>(new FeeRequest { TxBlob = Signed(null) }),
                () => node.Client.Request<JsonElement>("fee", new JsonObject { ["tx_json"] = Decoded(Signed(null)) }),
                () => node.Client.Request<JsonElement>("fee", new JsonObject { ["TX_BLOB"] = Signed(21338) }),
                () => node.Client.Request<JsonElement>("fee", new JsonObject { ["tx_json"] = unsigned.DeepClone() }),
                () => node.Client.Request<JsonElement>("fee", new JsonObject { ["tx_blob"] = 5 }),
                () => node.Client.Request<JsonElement>(new SimulateRequest { TxBlob = XahauBinary.Encode(unsigned) }),
                () => node.Client.Request<JsonElement>(new SimulateRequest { TxJson = unsigned }),
                () => node.Client.Request<JsonElement>(
                    "simulate", new JsonObject { ["tx_json"] = new JsonObject { ["networkid"] = 21338 } }),
                () => node.Client.Request<JsonElement>(
                    "simulate", new JsonObject { ["tx_json"] = new JsonObject { ["NetworkID"] = "21338" } }),
            };
            for (int i = 0; i < refused.Length; i++)
                await AssertRefusedAsync(refused[i], $"request {i}");
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        public void TestUPlaceholdersOfTheEstimate_AreSent()
        {
            foreach (AutofillOptions options in new[] { AutofillOptions.SignedBy(Key.PublicKey), AutofillOptions.MultisignedBy(3) })
            {
                JsonObject prepared = XahauWallet.Prepare(Payment(21337), options.PublicKey, XahauNetwork.Mainnet);
                JsonObject request = new() { ["command"] = "fee", ["tx_blob"] = FeeEstimate.Blob(prepared, options) };
                Assert.AreEqual("fee", OutgoingRequest.Check(request, XahauNetwork.Mainnet));
            }

            // Without a signature nobody can submit it anywhere.
            JsonObject unsigned = Payment(null);
            unsigned["SigningPubKey"] = "";
            OutgoingRequest.Check(new JsonObject { ["command"] = "fee", ["tx_blob"] = XahauBinary.Encode(unsigned) }, XahauNetwork.Mainnet);
        }

        /// <summary>
        /// The node would refuse all of these, but nobody says that the first thing that sees them is a node. One signature or
        /// several, and all of them right, is what a signed transaction is.
        /// </summary>
        [TestMethod]
        public async Task TestUWithoutARightSignature_IsNotSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            XahauWallet second = new(SecondKey, XahauNetwork.Mainnet);
            XahauWallet third = new(LedgerKey.FromEntropy(Enumerable.Repeat((byte)8, 16).ToArray(), "secp256k1"), XahauNetwork.Mainnet);
            JsonObject alone = Decoded(Signed(21337));
            JsonObject together = Decoded(
                XahauWallet.Combine(second.SignFor(Payment(21337)).Blob, third.SignFor(Payment(21337)).Blob).Blob);
            OutgoingCheck.Verify(XahauBinary.Encode(alone), XahauNetwork.Mainnet);
            OutgoingCheck.Verify(XahauBinary.Encode(together), XahauNetwork.Mainnet);

            JsonObject backwards = together.DeepClone().AsObject();
            backwards["Signers"] = new JsonArray(together["Signers"]!.AsArray().Reverse().Select(signer => signer!.DeepClone()).ToArray());
            JsonObject twice = together.DeepClone().AsObject();
            twice["Signers"] = new JsonArray(
                together["Signers"]![0]!.DeepClone(), together["Signers"]![0]!.DeepClone());
            Dictionary<string, JsonObject> refused = new()
            {
                ["no signature"] = WalletTransactions.Change(alone.DeepClone().AsObject(), "\"TxnSignature\":null"),
                ["an empty signature"] = WalletTransactions.Change(alone.DeepClone().AsObject(), "\"TxnSignature\":\"\""),
                ["another amount"] = WalletTransactions.Change(alone.DeepClone().AsObject(), "\"Amount\":\"6\""),
                ["another key"] = WalletTransactions.Change(
                    alone.DeepClone().AsObject(), $"\"SigningPubKey\":\"{SecondKey.PublicKey}\""),
                ["no key"] = WalletTransactions.Change(alone.DeepClone().AsObject(), "\"SigningPubKey\":\"\""),
                ["one and several"] = WalletTransactions.Change(
                    alone.DeepClone().AsObject(), $"\"Signers\":{together["Signers"]!.ToJsonString()}"),
                ["several, another amount"] = WalletTransactions.Change(together.DeepClone().AsObject(), "\"Amount\":\"6\""),
                ["several, no signer"] = WalletTransactions.Change(together.DeepClone().AsObject(), "\"Signers\":null"),
                ["several, backwards"] = backwards,
                ["several, one twice"] = twice,
            };
            foreach ((string kind, JsonObject transaction) in refused)
            {
                string blob = XahauBinary.Encode(transaction);
                await AssertRefusedAsync(() => node.Client.Submit(blob, XahauSubmitOptions.WithoutRecord), kind);
                await AssertRefusedAsync(() => node.Client.Request<JsonElement>(new SubmitRequest { TxBlob = blob }), kind);
                await AssertRefusedAsync(
                    () => node.Client.Request<JsonElement>(
                        "submit_multisigned", new JsonObject { ["tx_json"] = transaction.DeepClone() }),
                    kind);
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

            XahauSubmitResult sent = await node.Client.Submit(blob, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);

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
                () => node.Client.Submit(Manifest(change), XahauSubmitOptions.WithoutRecord));

            Assert.AreEqual(reason, refused.Reason, refused.Message);
            Assert.AreEqual(path, refused.Path);
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The account of the second signer of an <c>Import</c>.</summary>
        private const string ImportSigner = WalletTransactions.Two;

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

                JsonObject several = WalletTransactions.Valid(type, Key.DerivedAddress);
                XahauWallet[] signers = { second };
                // Every signer of the proof of an Import has to sign it, and one signer is refused.
                if (type == "Import")
                {
                    signers = new[] { second, new XahauWallet(LedgerKey.FromSeed(ImportProofs.Seed), XahauNetwork.Mainnet,
                        ImportSigner) };
                    several = ImportProofs.ForSigner(several, signers);
                }
                string together = XahauWallet.Combine(signers.Select(signer => signer.SignFor(several).Blob).ToArray()).Blob;
                OutgoingCheck.Verify(together, XahauNetwork.Mainnet);
                OutgoingCheck.Verify(Decoded(together).ToJsonString(), XahauNetwork.Mainnet);
            }
        }

        /// <summary>
        /// The signature is right and the rules of the wallet are broken: whoever signed it, by bytes it meets the same rules as by
        /// JSON.
        /// </summary>
        [TestMethod]
        [DataRow("\"Sequence\":0", "Sequence")]
        [DataRow("\"Sequence\":0,\"TicketSequence\":0", "TicketSequence")]
        [DataRow("\"Amount\":{\"currency\":\"USD\",\"issuer\":\"rrrrrrrrrrrrrrrrrrrrBZbvji\",\"value\":\"1\"}", "Amount.issuer")]
        [DataRow("\"Amount\":{\"currency\":\"0000000000000000000000005841480000000000\",\"issuer\":\"" + WalletTransactions.One + "\",\"value\":\"1\"}", "Amount.currency")]
        [DataRow("\"Amount\":" + WalletTransactions.Token + ",\"SendMax\":\"9\",\"Paths\":[[{\"account\":\"rrrrrrrrrrrrrrrrrrrrBZbvji\"}]]", "Paths[0][0]")]
        [DataRow("\"TransactionType\":\"ClaimReward\",\"Destination\":null,\"Amount\":null,\"Issuer\":\"" + WalletTransactions.Two
            + "\",\"ClaimCurrency\":{\"currency\":\"0000000000000000000000000000000000000001\",\"issuer\":\"" + WalletTransactions.One + "\"}", "ClaimCurrency.currency")]
        [DataRow("\"TransactionType\":\"SignerListSet\",\"Destination\":null,\"Amount\":null,\"SignerQuorum\":3,\"SignerEntries\":[{\"SignerEntry\":{\"Account\":\"rrrrrrrrrrrrrrrrrrrrBZbvji\",\"SignerWeight\":3}}]", "SignerEntries[0].SignerEntry.Account")]
        [DataRow("\"TransactionType\":\"Import\",\"Destination\":null,\"Amount\":null,\"Blob\":\"\",\"Sequence\":0", "Fee")]
        public async Task TestUBytesThatBreakARuleOfTheWallet_AreNotSent(string change, string path)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject transaction = WalletTransactions.Change(Payment(21337), change);
            string blob = SignedByHand(transaction, Key);

            foreach (Func<Task> send in new Func<Task>[]
                {
                    () => node.Client.Submit(blob, XahauSubmitOptions.WithoutRecord),
                    () => node.Client.Request<JsonElement>("submit", new JsonObject { ["tx_blob"] = blob }),
                })
            {
                XahauTransactionException refused = (XahauTransactionException)await AssertRefusedAsync(send, change);
                Assert.AreEqual(path, refused.Path, refused.Message);
            }
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>
        /// The node takes an <c>Import</c> only from the signers of its proof. A part that one of two has signed is no transaction to
        /// send, although its signature is right, and neither is one that another key has signed.
        /// </summary>
        [TestMethod]
        [DataRow("a part")]
        [DataRow("another key")]
        public async Task TestUImportWithoutTheSignersOfItsProof_IsNotSent(string kind)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject import = WalletTransactions.Valid("Import", Key.DerivedAddress);
            string blob;
            if (kind == "a part")
            {
                XahauWallet second = new(SecondKey, XahauNetwork.Mainnet);
                XahauWallet third = new(LedgerKey.FromSeed(ImportProofs.Seed), XahauNetwork.Mainnet, ImportSigner);
                blob = second.SignFor(ImportProofs.ForSigner(import, second, third)).Blob;
            }
            else
            {
                blob = SignedByHand(import, SecondKey);
            }

            foreach (Func<Task> send in new Func<Task>[]
                {
                    () => node.Client.Submit(blob, XahauSubmitOptions.WithoutRecord),
                    () => node.Client.Request<JsonElement>("inject", new JsonObject { ["tx_blob"] = blob }),
                })
            {
                XahauTransactionException refused = (XahauTransactionException)await AssertRefusedAsync(send, kind);
                Assert.AreEqual(XahauRefusalReason.OtherSigner, refused.Reason, refused.Message);
            }
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>The bytes of any transaction with a signature that is right, as another program makes them.</summary>
        private static string SignedByHand(JsonObject transaction, LedgerKey key)
        {
            transaction["SigningPubKey"] = key.PublicKey;
            transaction["TxnSignature"] = Convert.ToHexString(
                key.Sign(Convert.FromHexString(XahauBinary.EncodeForSigning(transaction))));
            return XahauBinary.Encode(transaction);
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
                    return client.Submit(Signed(id), XahauSubmitOptions.WithoutRecord);
                case "wait blob":
                    return client.SubmitAndWait(Signed(id), XahauSubmitOptions.WithoutRecord);
                case "submit signature":
                    string blob = Signed(id);
                    return client.Submit(new XahauSignature(blob, XahauBinary.TransactionHash(blob)!), XahauSubmitOptions.WithoutRecord);
                case "submit transaction":
                    return client.Submit(new TypedTransaction(Payment(id), XahauTransactionType.Payment), wallet, XahauSubmitOptions.WithoutRecord);
                case "wait transaction":
                    return client.SubmitAndWait(WalletTransactions.Dictionary(Payment(id)), wallet, XahauSubmitOptions.WithoutRecord);
                case "multisigned":
                    return client.SubmitMultisigned(Payment(id), new[] { second }, XahauSubmitOptions.WithoutRecord);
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
            if (id is long named)
            {
                XahauNetwork network = named switch
                {
                    21337 => XahauNetwork.Mainnet,
                    21338 => XahauNetwork.Testnet,
                    _ => XahauNetwork.Custom((uint)named, isTest: false),
                };
                return Decoded(new XahauWallet(SecondKey, network).SignFor(Payment(id)).Blob);
            }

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
                 "SigningPubKey":"","TxnSignature":""}
                """)!.AsObject();
            // The library checks the signatures of the manifest, so they are real ones.
            transaction["Manifest"] = TestManifests.Sign(TestManifests.Fields(Key, SecondKey, 1, "example.com"), Key, SecondKey);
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
