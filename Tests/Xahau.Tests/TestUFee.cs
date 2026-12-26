using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Client;
using Xrpl.Core;
using Xrpl.Keypairs;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>Autofill completes a transaction, and has the node calculate the fee of exactly that one.</summary>
    [TestClass]
    public class TestUFee
    {
        private const uint OpenLedger = 900;
        private const string Payment = "\"Destination\":\"" + WalletTransactions.One + "\",\"Amount\":\"5\"";

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey EdKey = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");

        private static AutofillOptions Signed => AutofillOptions.SignedBy(Key);

        // What is filled in

        [TestMethod]
        [DataRow("json")]
        [DataRow("dictionary")]
        [DataRow("class")]
        public async Task TestUMissingFields_AreFilledInAndTheFeeComesLast(string way)
        {
            await using Setup setup = await Setup.CreateAsync(openLedgerFee: "4711");
            JsonObject given = Make("Payment", Payment);
            string before = given.ToJsonString();

            JsonObject filled = await FillAsync(setup.Client, given, way);

            JsonObject expected = Make("Payment", Payment);
            expected["NetworkID"] = 21337;
            expected["Sequence"] = 7;
            expected["LastLedgerSequence"] = OpenLedger + 20;
            expected["Fee"] = "4711";
            AssertSame(expected, filled);
            Assert.AreEqual(before, given.ToJsonString(), "the object of the caller has changed");

            Assert.AreEqual("server_info,account_info,fee", setup.Session.Commands);
            JsonNode question = setup.Sent("account_info");
            Assert.AreEqual("current", question["ledger_index"]!.GetValue<string>());
            Assert.IsTrue(question["queue"]!.GetValue<bool>());

            // The transaction that was priced is the one that came back, but for the fee and the signature.
            JsonObject priced = setup.Priced();
            Assert.AreEqual("0", priced["Fee"]!.GetValue<string>());
            Assert.AreEqual(Key.PublicKey.ToUpperInvariant(), priced["SigningPubKey"]!.GetValue<string>());
            Assert.AreEqual(new string('F', 144), priced["TxnSignature"]!.GetValue<string>());
            priced.Remove("SigningPubKey");
            priced.Remove("TxnSignature");
            priced["Fee"] = "4711";
            AssertSame(expected, priced);
        }

        [TestMethod]
        [DataRow("json")]
        [DataRow("dictionary")]
        [DataRow("class")]
        public async Task TestUWhatTheCallerGave_Stays(string way)
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject given = Make(
                "Payment", Payment + ",\"NetworkID\":21337,\"Sequence\":3,\"LastLedgerSequence\":5,\"Fee\":\"9000000\",\"Flags\":2147483648");

            JsonObject filled = await FillAsync(setup.Client, given, way, Signed with { MaxFeeDrops = 9_000_000 });

            AssertSame(given, filled);
            // Without a limit of the caller there is none: the default one is for the estimate.
            AssertSame(given, await FillAsync(setup.Client, given, way));
            Assert.AreEqual("server_info", setup.Session.Commands);
        }

        /// <summary>The transaction can come from somebody else, and who sets a limit means the fee that is paid.</summary>
        [TestMethod]
        [DataRow("json")]
        [DataRow("dictionary")]
        [DataRow("class")]
        public async Task TestUFeeOfTheCallerAboveHisLimit_IsRefused(string way)
        {
            await using Setup setup = await Setup.CreateAsync();

            FeeLimitExceededException refused = await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                () => FillAsync(setup.Client, Make("Payment", Payment + ",\"Fee\":\"50000000\""), way, Signed with { MaxFeeDrops = 100_000 }));

            Assert.AreEqual(50_000_000ul, refused.RequiredDrops);
            Assert.AreEqual(100_000ul, refused.LimitDrops);
            await setup.AssertNothingAskedAsync();
        }

        /// <summary>What comes back is what was priced, whatever the caller does with his objects meanwhile.</summary>
        [TestMethod]
        public async Task TestUDictionary_ComesBackAsItWasPriced()
        {
            Dictionary<string, object> amount = new() { ["currency"] = "USD", ["issuer"] = WalletTransactions.Two, ["value"] = "1" };
            List<object> memos = new() { WalletTransactions.Dictionary(JsonNode.Parse("{\"Memo\":{\"MemoData\":\"AB\"}}")!.AsObject()) };
            Dictionary<string, object> given = new()
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Key.DerivedAddress,
                ["Destination"] = WalletTransactions.One,
                ["Amount"] = amount,
                ["SendMax"] = XahauAmount.Native(7),
                ["Flags"] = 2147483648u,
                ["Memos"] = memos,
            };
            await using LedgerNode node = new(XahauNetwork.Mainnet)
            {
                Intercept = (_, request) =>
                {
                    if (request.Command == "fee")
                    {
                        amount["value"] = "9";
                        memos.Clear();
                    }
                    return Task.FromResult(false);
                },
            };
            await node.ConnectAsync();

            Dictionary<string, object> filled = await node.Client.Autofill(given, Signed).WaitAsync(Observed<int>.Limit);

            Dictionary<string, object> returned = (Dictionary<string, object>)filled["Amount"];
            Assert.AreEqual("1", returned["value"]);
            Assert.AreEqual(1, ((List<object>)filled["Memos"]).Count);
            Assert.AreEqual("7", filled["SendMax"]);
            Assert.AreEqual(2147483648L, filled["Flags"]);
            Assert.AreEqual(LedgerNode.NextSequence, filled["Sequence"]);
            // Nor does the result lead back to the object of the caller.
            returned["value"] = "5";
            Assert.AreEqual("9", amount["value"]);
            new XahauWallet(Key, XahauNetwork.Mainnet).Sign(filled);
        }

        [TestMethod]
        public async Task TestUEveryGivenField_StaysWhileTheOthersAreFilledIn()
        {
            foreach ((string name, string value) in new[] { ("Sequence", "3"), ("LastLedgerSequence", "5"), ("Fee", "\"3\"") })
            {
                await using Setup setup = await Setup.CreateAsync();

                JsonObject filled = await setup.Client.Autofill(Make("Payment", $"{Payment},\"{name}\":{value}"), Signed);

                Assert.AreEqual(value, filled[name]!.ToJsonString(), name);
                foreach (string other in new[] { "NetworkID", "Sequence", "LastLedgerSequence", "Fee" })
                    Assert.IsTrue(filled.ContainsKey(other), $"{other} beside {name}");
            }
        }

        [TestMethod]
        [DataRow("json")]
        [DataRow("dictionary")]
        [DataRow("class")]
        public async Task TestUAnotherNetwork_IsAnErrorAndNothingIsAsked(string way)
        {
            await using Setup setup = await Setup.CreateAsync();
            foreach (long id in new long[] { 21338, 12345, 0 })
            {
                XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                    () => FillAsync(setup.Client, Make("Payment", $"{Payment},\"NetworkID\":{id}"), way));

                Assert.AreEqual(XahauRefusalReason.OtherNetwork, refused.Reason);
                Assert.AreEqual("NetworkID", refused.Path);
            }
            await setup.AssertNothingAskedAsync();
        }

        [TestMethod]
        [DataRow("SetManifest", "\"Manifest\":\"00\"", XahauRefusalReason.TypeCannotBeSent)]
        [DataRow("Payment", Payment + ",\"TxnSignature\":\"00\"", XahauRefusalReason.AlreadySigned)]
        [DataRow("Payment", Payment + ",\"Signers\":[]", XahauRefusalReason.AlreadySigned)]
        [DataRow("Payment", Payment + ",\"SigningPubKey\":\"" + WalletTransactions.Key + "\"", XahauRefusalReason.OtherSigner)]
        [DataRow("Payment", Payment + ",\"TicketSequence\":4,\"Sequence\":3", XahauRefusalReason.Rule)]
        [DataRow("Payment", "\"Amount\":\"5\"", XahauRefusalReason.Field)]
        [DataRow("Payment", Payment + ",\"sequence\":3", XahauRefusalReason.Field)]
        public async Task TestUWhatTheWalletWouldNotSign_IsRefusedBeforeAnyRequest(
            string type, string fields, XahauRefusalReason reason)
        {
            await using Setup setup = await Setup.CreateAsync();

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => setup.Client.Autofill(Make(type, fields), Signed));

            Assert.AreEqual(reason, refused.Reason, refused.Message);
            await setup.AssertNothingAskedAsync();
        }

        /// <summary>The node reads any other value of Flags as a claim (ClaimReward.cpp:134).</summary>
        [TestMethod]
        public async Task TestUFlags_AreNotTouched()
        {
            await using Setup setup = await Setup.CreateAsync();

            JsonObject optOut = await setup.Client.Autofill(Make("ClaimReward", "\"Flags\":1"), Signed);
            JsonObject payment = await setup.Client.Autofill(Make("Payment", Payment), Signed);

            Assert.AreEqual(1, optOut["Flags"]!.GetValue<int>());
            Assert.IsFalse(payment.ContainsKey("Flags"));
        }

        [TestMethod]
        [DataRow("NetworkID")]
        [DataRow("Sequence")]
        [DataRow("LastLedgerSequence")]
        [DataRow("Fee")]
        public async Task TestUClassThatIgnoresAField_IsNotPassedOn(string field)
        {
            await using Setup setup = await Setup.CreateAsync();

            InvalidOperationException thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => setup.Client.Autofill(new Careless(Make("Payment", Payment), field), Signed));

            StringAssert.Contains(thrown.Message, nameof(IXahauTransaction.WithFilled));
        }

        /// <summary>The caller would find his own object changed.</summary>
        [TestMethod]
        public async Task TestUClassThatGivesItself_IsNotPassedOn()
        {
            await using Setup setup = await Setup.CreateAsync();

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => setup.Client.Autofill(new Careless(Make("Payment", Payment), ignored: null), Signed));
        }

        // Sequence and LastLedgerSequence

        [TestMethod]
        [DataRow("{\"txn_count\":0}", 7u)]
        [DataRow("{\"txn_count\":1,\"transactions\":[{\"seq\":7}]}", 8u)]
        [DataRow("{\"txn_count\":3,\"transactions\":[{\"seq\":7},{\"seq\":8},{\"seq\":10}]}", 9u)]
        [DataRow("{\"txn_count\":1,\"transactions\":[{\"seq\":9}]}", 7u)]
        [DataRow("{\"txn_count\":2,\"transactions\":[{\"seq\":5},{\"seq\":6}]}", 7u)]
        [DataRow("{\"txn_count\":1,\"transactions\":[{\"ticket\":7}]}", 7u)]
        public async Task TestUSequence_IsTheFirstThatTheQueueLeavesFree(string queue, uint expected)
        {
            await using Setup setup = await Setup.CreateAsync(account: Account(queue));

            JsonObject filled = await setup.Client.Autofill(Make("Payment", Payment), Signed);

            Assert.AreEqual(expected, filled["Sequence"]!.GetValue<uint>());
        }

        [TestMethod]
        public async Task TestUTicket_HasTheSequenceZero()
        {
            await using Setup setup = await Setup.CreateAsync();

            JsonObject filled = await setup.Client.Autofill(Make("Payment", Payment + ",\"TicketSequence\":4"), Signed);

            Assert.AreEqual(0u, filled["Sequence"]!.GetValue<uint>());
            Assert.AreEqual(OpenLedger + 20, filled["LastLedgerSequence"]!.GetValue<uint>());
            Assert.AreEqual("server_info,ledger_current,fee", setup.Session.Commands);
        }

        [TestMethod]
        [DataRow(4u)]
        [DataRow(200u)]
        public async Task TestULastLedgerDistance_CanBeChosen(uint distance)
        {
            await using Setup setup = await Setup.CreateAsync();
            AutofillOptions options = Signed with { LastLedgerDistance = distance };

            JsonObject filled = await setup.Client.Autofill(Make("Payment", Payment), options);
            JsonObject given = await setup.Client.Autofill(Make("Payment", Payment + ",\"LastLedgerSequence\":950"), options);

            Assert.AreEqual(OpenLedger + distance, filled["LastLedgerSequence"]!.GetValue<uint>());
            Assert.AreEqual(950u, given["LastLedgerSequence"]!.GetValue<uint>(), "what the transaction has stays");
        }

        /// <summary>The queue of the node needs a few ledgers, and a proof needs all of them to be still there.</summary>
        [TestMethod]
        [DataRow(0u)]
        [DataRow(3u)]
        [DataRow(201u)]
        [DataRow(uint.MaxValue)]
        public void TestULastLedgerDistance_HasLimits(uint distance)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Signed with { LastLedgerDistance = distance });
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => XahauSubmitOptions.WithoutRecord with { LastLedgerDistance = distance });
        }

        /// <summary>The fee is that of the transaction as it was at the start. Nothing is signed or sent for the changed one.</summary>
        [TestMethod]
        public async Task TestUTypedTransactionChangedMeanwhile_IsNotPassedOn()
        {
            JsonObject content = Make("Payment", Payment);
            TypedTransaction payment = new(content, XahauTransactionType.Payment);
            await using LedgerNode node = new(XahauNetwork.Mainnet)
            {
                Intercept = (_, request) =>
                {
                    if (request.Command == "fee")
                        content["Amount"] = content["Amount"]!.GetValue<string>() + "0";
                    return Task.FromResult(false);
                },
            };
            await node.ConnectAsync();

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => node.Client.Autofill(payment, Signed).WaitAsync(Observed<int>.Limit));

            // Submit reads the object once, so what it signs is what was priced.
            string amount = content["Amount"]!.GetValue<string>();
            await node.Client.Submit(payment, new XahauWallet(Key, XahauNetwork.Mainnet), XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);
            string sent = node.Sent("submit")["tx_blob"]!.GetValue<string>();
            Assert.AreEqual(amount, XahauBinary.Decode(sent, out _)!["Amount"]!.GetValue<string>());
            Assert.AreEqual(amount + "0", content["Amount"]!.GetValue<string>());
        }

        [TestMethod]
        public async Task TestUMissingLedgerIndex_IsNamed()
        {
            await using Setup setup = await Setup.CreateAsync(ledger: "{}");

            UnreadableResultException thrown = await Assert.ThrowsExactlyAsync<UnreadableResultException>(
                () => setup.Client.Autofill(Make("Payment", Payment + ",\"TicketSequence\":4"), Signed));

            Assert.AreEqual("ledger_current", thrown.Command);
            StringAssert.Contains(thrown.Message, "at ledger_current_index.");
        }

        // Fee

        /// <summary>The node counts a free transaction as one of 1 drop then (TxQ.cpp:2190-2194).</summary>
        [TestMethod]
        public async Task TestUFreeTransactionOnABusyNetwork_GetsWhatTheNodeSays()
        {
            await using Setup setup = await Setup.CreateAsync(
                fee: "{\"drops\":{\"base_fee\":\"0\",\"open_ledger_fee\":\"4\"},\"fee_hooks_feeunits\":\"0\"}");

            JsonObject filled = await setup.Client.Autofill(Make("SetRegularKey", "\"RegularKey\":\"" + WalletTransactions.One + "\""), Signed);

            Assert.AreEqual("4", filled["Fee"]!.GetValue<string>());
        }

        /// <summary>More than there is XAH. Only the caller's own limit lets it through to the rules.</summary>
        [TestMethod]
        public async Task TestUFeeThatNoTransactionCanHave_IsRefused()
        {
            await using Setup setup = await Setup.CreateAsync(openLedgerFee: "9223372036854775807");

            XahauTransactionException thrown = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => setup.Client.Autofill(Make("Payment", Payment), Signed with { MaxFeeDrops = ulong.MaxValue }));

            Assert.AreEqual("Fee", thrown.Path);
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        [DataRow(32)]
        public async Task TestUSeveralSigners_AreInTheEstimate(int count)
        {
            await using Setup setup = await Setup.CreateAsync();

            JsonObject filled = await setup.Client.Autofill(
                Make("Payment", Payment), AutofillOptions.MultisignedBy(count));

            JsonObject priced = setup.Priced();
            Assert.AreEqual(string.Empty, priced["SigningPubKey"]!.GetValue<string>());
            Assert.IsFalse(priced.ContainsKey("TxnSignature"));
            JsonObject[] signers = priced["Signers"]!.AsArray().Select(item => item!["Signer"]!.AsObject()).ToArray();
            Assert.AreEqual(count, signers.Length);
            string[] accounts = signers
                .Select(signer => Convert.ToHexString(XrplCodec.DecodeAccountID(signer["Account"]!.GetValue<string>())))
                .ToArray();
            CollectionAssert.AreEqual(accounts.Distinct().Order(StringComparer.Ordinal).ToArray(), accounts);
            foreach (JsonObject signer in signers)
            {
                Assert.AreEqual(66, signer["SigningPubKey"]!.GetValue<string>().Length);
                Assert.AreEqual(144, signer["TxnSignature"]!.GetValue<string>().Length);
            }
            Assert.IsFalse(filled.ContainsKey("Signers"));
            Assert.IsFalse(filled.ContainsKey("SigningPubKey"));
        }

        /// <summary>
        /// For each type that a user signs: the estimate is about a transaction as large as the signed one, and its signature
        /// is worth nothing.
        /// </summary>
        [TestMethod]
        public async Task TestUEveryType_IsPricedInTheSizeItHasAndCannotBeSent()
        {
            await using Setup setup = await Setup.CreateAsync(openLedgerFee: "10");
            foreach (LedgerKey key in new[] { Key, EdKey })
            {
                XahauWallet wallet = new(key, XahauNetwork.Mainnet);
                foreach (string type in WalletTransactions.Fields.Keys)
                {
                    JsonObject given = WalletTransactions.Valid(type, key.DerivedAddress);
                    foreach (string name in new[] { "NetworkID", "Sequence", "Fee" })
                        given.Remove(name);

                    JsonObject filled = await setup.Client.Autofill(
                        given, AutofillOptions.SignedBy(key) with { MaxFeeDrops = 10 });

                    XahauSignature signed = wallet.Sign(filled);
                    string blob = setup.PricedBlob();
                    // A secp256k1 signature is up to two bytes shorter, seldom more.
                    int longer = (blob.Length - signed.Blob.Length) / 2;
                    Assert.IsTrue(key == EdKey ? longer == 0 : longer is >= 0 and < 8, $"{type}: {longer} bytes");
                    JsonObject priced = XahauBinary.Decode(blob, out _)!;
                    byte[] signature = Convert.FromHexString(priced["TxnSignature"]!.GetValue<string>());
                    priced.Remove("TxnSignature");
                    byte[] message = Convert.FromHexString(XahauBinary.EncodeForSigning(priced));
                    Assert.IsFalse(CanonicalSignature.Is(key.PublicKey, signature), type);
                    Assert.IsFalse(LedgerKey.Verify(key.PublicKey, message, signature), type);
                }
            }
        }

        [TestMethod]
        [DataRow("2000000", null, null)]
        [DataRow("2000001", null, 2_000_000ul)]
        [DataRow("11", 10ul, 10ul)]
        [DataRow("10", 10ul, null)]
        [DataRow("0", 0ul, null)]
        [DataRow("2000001", 2_000_001ul, null)]
        [DataRow("100000000000000000", null, 2_000_000ul)]
        [DataRow("9223372036854775807", 5ul, 5ul)]
        [DataRow("100000000000000000", ulong.MaxValue, null)]
        public async Task TestULimit_IsNeverCutTo(string fee, ulong? limit, ulong? exceeded)
        {
            await using Setup setup = await Setup.CreateAsync(openLedgerFee: fee);
            AutofillOptions options = Signed with { MaxFeeDrops = limit };

            if (exceeded is null)
            {
                Assert.AreEqual(fee, (await setup.Client.Autofill(Make("Payment", Payment), options))["Fee"]!.GetValue<string>());
                return;
            }
            FeeLimitExceededException thrown = await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                () => setup.Client.Autofill(Make("Payment", Payment), options));

            Assert.AreEqual(ulong.Parse(fee), thrown.RequiredDrops);
            Assert.AreEqual(exceeded, thrown.LimitDrops);
            StringAssert.Contains(thrown.Message, fee);
            StringAssert.Contains(thrown.Message, exceeded.ToString());
        }

        [TestMethod]
        [DataRow(null, 7_000_000ul)]
        [DataRow(6_999_999ul, 6_999_999ul)]
        public async Task TestUSetHook_MayCostWhatItsCodeCosts(ulong? given, ulong limit)
        {
            string hooks = $$$"""
                "Hooks":[{"Hook":{"CreateCode":"0061736D{{{new string('A', 2 * 5996)}}}","HookOn":"{{{WalletTransactions.Mask}}}",
                "HookNamespace":"{{{WalletTransactions.Hash}}}","HookApiVersion":0}},{"Hook":{}},
                {"Hook":{"CreateCode":"0061736D{{{new string('B', 2 * 3996)}}}","HookOn":"{{{WalletTransactions.Mask}}}",
                "HookNamespace":"{{{WalletTransactions.Hash}}}","HookApiVersion":0}}]
                """;
            await using Setup atLimit = await Setup.CreateAsync(openLedgerFee: $"{limit}");
            await using Setup above = await Setup.CreateAsync(openLedgerFee: $"{limit + 1}");
            AutofillOptions options = Signed with { MaxFeeDrops = given };

            JsonObject filled = await atLimit.Client.Autofill(Make("SetHook", hooks), options);
            FeeLimitExceededException thrown = await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                () => above.Client.Autofill(Make("SetHook", hooks), options));

            Assert.AreEqual($"{limit}", filled["Fee"]!.GetValue<string>());
            Assert.AreEqual(limit, thrown.LimitDrops);
        }

        // What the node or a gateway answers

        [TestMethod]
        [DataRow("account_info", "{\"queue_data\":{\"txn_count\":0},\"ledger_current_index\":900}", "account_data.Account")]
        [DataRow("account_info", "{\"account_data\":{\"Sequence\":7},\"queue_data\":{\"txn_count\":0},\"ledger_current_index\":900}", "account_data.Account")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"" + WalletTransactions.One + "\",\"Sequence\":7},\"queue_data\":{\"txn_count\":0},\"ledger_current_index\":900}", "account_data.Account")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\"},\"queue_data\":{\"txn_count\":0},\"ledger_current_index\":900}", "account_data.Sequence")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"queue_data\":{\"txn_count\":0},\"ledger_index\":899}", "ledger_current_index")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"ledger_current_index\":900}", "queue_data.txn_count")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"ledger_current_index\":900,\"queue_data\":{\"txn_count\":1}}", "queue_data.transactions")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"ledger_current_index\":900,\"queue_data\":{\"txn_count\":1,\"transactions\":[{}]}}", "queue_data.transactions[].seq")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"ledger_current_index\":900,\"queue_data\":{\"txn_count\":0,\"transactions\":[{\"seq\":7}]}}", "queue_data.transactions")]
        [DataRow("account_info", "{\"account_data\":{\"Account\":\"@\",\"Sequence\":7},\"ledger_current_index\":900,\"queue_data\":{\"txn_count\":2,\"transactions\":[{\"seq\":7}]}}", "queue_data.transactions")]
        [DataRow("fee", "{\"fee_hooks_feeunits\":\"10\"}", "drops.open_ledger_fee")]
        [DataRow("fee", "{\"fee_hooks_feeunits\":\"10\",\"drops\":{\"base_fee\":\"10\"}}", "drops.open_ledger_fee")]
        [DataRow("fee", "{\"fee_hooks_feeunits\":\"10\",\"drops\":{\"open_ledger_fee\":\"-1\"}}", "drops.open_ledger_fee")]
        [DataRow("fee", "{\"drops\":{\"base_fee\":\"10\",\"open_ledger_fee\":\"10\"}}", "fee_hooks_feeunits")]
        public async Task TestUMissingMember_IsNamedAndNotGuessed(string command, string answer, string member)
        {
            await using Setup setup = command == "fee"
                ? await Setup.CreateAsync(fee: answer)
                : await Setup.CreateAsync(account: answer.Replace("@", Key.DerivedAddress, StringComparison.Ordinal));

            UnreadableResultException thrown = await Assert.ThrowsExactlyAsync<UnreadableResultException>(
                () => setup.Client.Autofill(Make("Payment", Payment), Signed));

            Assert.AreEqual(command, thrown.Command);
            StringAssert.Contains(thrown.Message, $"at {member}.");
        }

        [TestMethod]
        public async Task TestUTransactionTheNodeCannotRead_IsReportedWithItsExplanation()
        {
            await using Setup setup = await Setup.CreateAsync(
                feeError: "\"error\":\"invalidTransaction\",\"error_exception\":\"Transaction length invalid\"");

            XahauNodeException thrown = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => setup.Client.Autofill(Make("Payment", Payment), Signed));

            Assert.AreEqual("invalidTransaction", thrown.Error);
            StringAssert.Contains(thrown.Message, "Transaction length invalid");
        }

        // Accounts that do not exist

        [TestMethod]
        [DataRow("")]
        [DataRow(",\"Sequence\":0")]
        public async Task TestUFirstImport_CostsNothing(string more)
        {
            // The open ledger asks for more than usual, and the node then prices even a free transaction.
            await using Setup setup = await Setup.CreateAsync(
                accountError: $"\"error\":\"actNotFound\",\"account\":\"{Key.DerivedAddress}\"", openLedgerFee: "5");

            JsonObject filled = await setup.Client.Autofill(Make("Import", "\"Blob\":\"\"" + more), Signed);

            Assert.AreEqual(0, filled["Sequence"]!.GetValue<int>());
            Assert.AreEqual("0", filled["Fee"]!.GetValue<string>());
            Assert.AreEqual(OpenLedger + 20, filled["LastLedgerSequence"]!.GetValue<uint>());
            Assert.IsFalse(setup.Session.Commands.Contains("fee", StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task TestULaterImport_IsPricedLikeAnyOther()
        {
            await using Setup setup = await Setup.CreateAsync(openLedgerFee: "100");

            JsonObject filled = await setup.Client.Autofill(Make("Import", "\"Blob\":\"\""), Signed);

            Assert.AreEqual(7, filled["Sequence"]!.GetValue<int>());
            Assert.AreEqual("100", filled["Fee"]!.GetValue<string>());
        }

        /// <summary>With the Sequence 0 of a missing account the import of one that exists would be refused, or worse.</summary>
        [TestMethod]
        [DataRow(",\"account\":\"" + WalletTransactions.One + "\"")]
        [DataRow("")]
        public async Task TestUFirstImport_IsNotOneBecauseAnotherAccountIsMissing(string named)
        {
            await using Setup setup = await Setup.CreateAsync(accountError: $"\"error\":\"actNotFound\"{named}");

            await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => setup.Client.Autofill(Make("Import", "\"Blob\":\"\""), Signed));
        }

        [TestMethod]
        [DataRow("Payment", Payment)]
        [DataRow("Import", "\"Blob\":\"\",\"Issuer\":\"" + WalletTransactions.One + "\"")]
        public async Task TestUMissingAccount_IsAnErrorOtherwise(string type, string fields)
        {
            await using Setup setup = await Setup.CreateAsync(accountError: "\"error\":\"actNotFound\"");

            XahauNodeException thrown = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => setup.Client.Autofill(Make(type, fields), Signed));

            Assert.AreEqual("actNotFound", thrown.Error);
        }

        // Arguments

        [TestMethod]
        public void TestUOptions_TakeOnlyWhatCanSign()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => AutofillOptions.SignedBy((LedgerKey)null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => AutofillOptions.SignedBy((string)null!));
            foreach (string text in new[] { "", "02", new string('0', 66), "snoPBrXtMeMyMHUVTgbuqAfg1SUTb" })
            {
                ArgumentException thrown = Assert.ThrowsExactly<ArgumentException>(() => AutofillOptions.SignedBy(text));
                if (text.Length > 2)
                    Assert.IsFalse(thrown.Message.Contains(text, StringComparison.Ordinal), "the value is in the message");
            }
            foreach (int signers in new[] { -1, 0, 33 })
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AutofillOptions.MultisignedBy(signers));
            Assert.AreEqual(AutofillOptions.SignedBy(Key), AutofillOptions.SignedBy(Key.PublicKey.ToLowerInvariant()));
        }

        /// <summary>A secret ed25519 key has the form of a public one, so no check can refuse it.</summary>
        [TestMethod]
        public void TestUOptions_DoNotPrintTheKeyThatWasGiven()
        {
            string secret = XrplKeypairs.DeriveKeypair(XrplKeypairs.GenerateSeed(algorithm: "ed25519")).Pk();

            string text = AutofillOptions.SignedBy(secret).ToString();

            Assert.IsFalse(text.Contains(secret, StringComparison.OrdinalIgnoreCase), "the key is in the text");
        }

        [TestMethod]
        public async Task TestUArguments_AreChecked()
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject payment = Make("Payment", Payment);

            await Assert.ThrowsExactlyAsync<ArgumentNullException>(
                () => ((IXahauClient)null!).Autofill(payment, Signed));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => setup.Client.Autofill((JsonObject)null!, Signed));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => setup.Client.Autofill((TypedTransaction)null!, Signed));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(
                () => setup.Client.Autofill((Dictionary<string, object>)null!, Signed));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => setup.Client.Autofill(payment, null!));
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => setup.Client.Autofill(payment, Signed, new CancellationToken(canceled: true)));
        }

        private static string Account(string queue) =>
            $$"""{"account_data":{"Account":"{{Key.DerivedAddress}}","Sequence":7},"ledger_current_index":{{OpenLedger}},"queue_data":{{queue}},"validated":false}""";

        /// <summary>A transaction with nothing but its type, its account and these members.</summary>
        private static JsonObject Make(string type, string fields) => WalletTransactions.Prove(JsonNode.Parse(
            $$"""{"TransactionType":"{{type}}","Account":"{{Key.DerivedAddress}}",{{fields}}}""")!.AsObject());

        private static async Task<JsonObject> FillAsync(
            IXahauClient client, JsonObject given, string way, AutofillOptions? options = null)
        {
            options ??= Signed;
            switch (way)
            {
                case "json":
                    return await client.Autofill(given, options);
                case "class":
                    TypedTransaction typed = new(given, Enum.Parse<XahauTransactionType>(given["TransactionType"]!.GetValue<string>()));
                    TypedTransaction filled = await client.Autofill(typed, options);
                    Assert.AreNotSame(typed, filled);
                    return filled.ToJson();
                default:
                    Dictionary<string, object> dictionary = WalletTransactions.Dictionary(given);
                    int members = dictionary.Count;
                    Dictionary<string, object> result = await client.Autofill(dictionary, options);
                    Assert.AreEqual(members, dictionary.Count, "the dictionary of the caller has changed");
                    return TransactionInput.Copy(result);
            }
        }

        /// <summary>Compares two objects whatever the order of their members.</summary>
        private static void AssertSame(JsonObject expected, JsonObject actual)
            => Assert.IsTrue(
                JsonNode.DeepEquals(JsonNode.Parse(expected.ToJsonString()), JsonNode.Parse(actual.ToJsonString())),
                $"expected {expected.ToJsonString()}, got {actual.ToJsonString()}");

        /// <summary>Leaves one field out when it is filled in, or fills in all of them in the object itself.</summary>
        private sealed class Careless : IXahauTransaction
        {
            private readonly JsonObject _json;
            private readonly string? _ignored;

            internal Careless(JsonObject json, string? ignored)
            {
                _json = json;
                _ignored = ignored;
            }

            public XahauTransactionType TransactionType => XahauTransactionType.Payment;

            public JsonObject ToJson() => _json.DeepClone().AsObject();

            public IXahauTransaction WithFilled(XahauFilledFields fields)
            {
                JsonObject json = _ignored is null ? _json : ToJson();
                json["NetworkID"] = fields.NetworkId;
                json["Sequence"] = fields.Sequence;
                json["LastLedgerSequence"] = fields.LastLedgerSequence;
                json["Fee"] = fields.Fee.Value;
                if (_ignored is null)
                    return this;
                json.Remove(_ignored);
                return new Careless(json, _ignored);
            }
        }

        /// <summary>A client that is connected to a node with prepared answers.</summary>
        private sealed class Setup : IAsyncDisposable
        {
            private readonly ScriptedNode _node;

            private Setup(ScriptedNode node, XahauClient client, NodeSession session)
            {
                _node = node;
                Client = client;
                Session = session;
            }

            internal XahauClient Client { get; }

            internal NodeSession Session { get; }

            /// <summary>Connects a client to a node that gives these results, or these members of an error.</summary>
            internal static async Task<Setup> CreateAsync(
                string openLedgerFee = "10",
                string? account = null,
                string? fee = null,
                string? accountError = null,
                string? feeError = null,
                string? ledger = null)
            {
                ledger ??= $$"""{"ledger_current_index":{{OpenLedger}}}""";
                account ??= Account("{\"txn_count\":0}");
                fee ??= $$"""{"drops":{"base_fee":"10","open_ledger_fee":"{{openLedgerFee}}"},"fee_hooks_feeunits":"10"}""";
                ScriptedNode node = new((session, request) => request.Command switch
                {
                    "server_info" => session.AnswerAsync(
                        request, "{\"info\":{\"network_id\":21337},\"native_currency_code\":\"XAH\"}"),
                    "account_info" when accountError is not null => FailAsync(session, request, accountError),
                    // About the account that was asked for, unless the answer names another one.
                    "account_info" => session.AnswerAsync(request, account.Replace(
                        Key.DerivedAddress, JsonNode.Parse(request.Text)!["account"]!.GetValue<string>(), StringComparison.Ordinal)),
                    "fee" when feeError is not null => FailAsync(session, request, feeError),
                    "fee" => session.AnswerAsync(request, fee),
                    "ledger_current" => session.AnswerAsync(request, ledger),
                    _ => session.AnswerAsync(request),
                });
                XahauClient client = new(node.Url, XahauNetwork.Mainnet, new TransportOptions { UseCustomPing = false });
                await client.Connect().WaitAsync(Observed<int>.Limit);
                return new Setup(node, client, await node.SessionAsync(0));
            }

            internal JsonNode Sent(string command)
                => JsonNode.Parse(Session.Requests.Items.Last(request => request.Command == command).Text)!;

            internal string PricedBlob() => Sent("fee")["tx_blob"]!.GetValue<string>();

            /// <summary>The transaction that the node was asked to price.</summary>
            internal JsonObject Priced() => XahauBinary.Decode(PricedBlob(), out _)!;

            /// <summary>A later request on the same connection would have arrived after any other.</summary>
            internal async Task AssertNothingAskedAsync()
            {
                await Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
                Assert.AreEqual("server_info,ping", Session.Commands);
            }

            public async ValueTask DisposeAsync()
            {
                await Client.DisposeAsync();
                _node.Dispose();
            }

            private static Task FailAsync(NodeSession session, NodeRequest request, string members) => session.SendAsync(
                $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",{members}}}");
        }
    }
}
