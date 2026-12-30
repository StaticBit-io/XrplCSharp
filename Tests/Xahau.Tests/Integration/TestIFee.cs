using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// The node takes the fee that autofill gives, and not a drop less. The expected numbers follow from
    /// <c>Transactor::calculateBaseFee</c> with the base fee of 10 drops that the stand has.
    /// </summary>
    [TestClass]
    public class TestIFee
    {
        private const long BaseFee = 10;

        [TestMethod]
        [DataRow("payment")]
        [DataRow("memo")]
        [DataRow("hook")]
        [DataRow("claim")]
        [DataRow("parameters of a hook")]
        public async Task TestIFilledFee_IsAcceptedAndOneDropLessIsNot(string kind)
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(sender.Secret);
            XahauWallet wallet = new(key, XahauNetwork.Mainnet);
            JsonObject payment = Payment(sender, receiver);
            long expected = BaseFee;
            if (kind == "memo")
            {
                payment["Memos"] = new JsonArray(new JsonObject { ["Memo"] = new JsonObject { ["MemoData"] = new string('A', 200) } });
                expected += 100;
            }
            else if (kind == "hook")
            {
                // The hook refuses a payment without the parameter and lets this one pass. The parameter has 1 + 3 bytes.
                await HookFixtures.InstallAsync(receiver.Address, receiver.Secret, HookFixture.State);
                payment["HookParameters"] = HookFixtures.StateKey("abc"u8.ToArray());
                expected += await HookFeeAsync(client, receiver) + 4;
            }
            // For the next two the node is not shown what is sent: the signature of the claim, and the value of the parameter.
            else if (kind == "claim")
            {
                string channel = await OpenChannelAsync(sender, receiver);
                string claimed = XahauProtocol.Codec.EncodeForSigningClaim(channel, 1000);
                payment = new JsonObject
                {
                    ["TransactionType"] = "PaymentChannelClaim",
                    ["Account"] = sender.Address,
                    ["Channel"] = channel,
                    ["Amount"] = "1000",
                    ["Balance"] = "1000",
                    ["PublicKey"] = key.PublicKey,
                    ["Signature"] = Convert.ToHexString(key.Sign(Convert.FromHexString(claimed))),
                };
            }
            else if (kind == "parameters of a hook")
            {
                HookParameter parameter = new()
                {
                    HookParameterName = "61",
                    HookParameterValue = Convert.ToHexString(RandomNumberGenerator.GetBytes(40)),
                };
                payment = new SetHook
                {
                    Account = sender.Address,
                    Hooks =
                    [
                        HookOperation.Create(
                            HookFixture.Accept.Code, HookNamespace.Parse(HookFixtures.Namespace),
                            HookMask.RunOnAllExcept(XahauTransactionType.SetHook), parameters: [parameter]),
                    ],
                }.ToJson();
                expected += (500 * HookFixture.Accept.Code.Length) + 41;
            }

            JsonObject filled = await client.Autofill(payment, AutofillOptions.SignedBy(key));
            long fee = Fee(filled);
            Assert.AreEqual(expected, fee);
            JsonObject cheaper = filled.DeepClone().AsObject();
            cheaper["Fee"] = (fee - 1).ToString(CultureInfo.InvariantCulture);
            JsonNode refused = await XahauStand.SubmitBlobAsync(wallet.Sign(cheaper).Blob);
            JsonNode accepted = await XahauStand.SubmitBlobAsync(wallet.Sign(filled).Blob);

            Report(kind, fee, refused);
            Assert.AreEqual("telINSUF_FEE_P", Result(refused), refused.ToJsonString());
            AssertTaken(accepted, fee);
        }

        /// <summary>The fee pays for a hook that can refuse the transaction, and is lost when it does.</summary>
        [TestMethod]
        public async Task TestIHookThatRefuses_IsInTheFee()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(receiver.Address, receiver.Secret, HookFixture.Reject);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(sender.Secret);

            JsonObject filled = await client.Autofill(Payment(sender, receiver), AutofillOptions.SignedBy(key));
            JsonNode result = await XahauStand.SubmitBlobAsync(new XahauWallet(key, XahauNetwork.Mainnet).Sign(filled).Blob);

            Report("reject", Fee(filled), null);
            Assert.AreEqual(BaseFee + await HookFeeAsync(client, receiver), Fee(filled));
            Assert.AreEqual("tecHOOK_REJECTED", Result(result), result.ToJsonString());
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public async Task TestISeveralSigners_PayABaseFeeEach(int count)
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(5_000_000);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = LedgerKey.FromSeed(sender.Secret);
            LedgerKey[] keys = Enumerable.Range(1, count)
                .Select(i => LedgerKey.FromEntropy(Enumerable.Repeat((byte)i, 16).ToArray(), i % 2 == 0 ? "ed25519" : "secp256k1"))
                .ToArray();
            JsonObject list = new()
            {
                ["TransactionType"] = "SignerListSet",
                ["Account"] = sender.Address,
                ["SignerQuorum"] = count,
                ["SignerEntries"] = new JsonArray(keys.Select(key => (JsonNode)new JsonObject
                {
                    ["SignerEntry"] = new JsonObject { ["Account"] = key.DerivedAddress, ["SignerWeight"] = 1 },
                }).ToArray()),
            };
            JsonObject filledList = await client.Autofill(list, AutofillOptions.SignedBy(master));
            JsonNode listed = await XahauStand.SubmitBlobAsync(new XahauWallet(master, XahauNetwork.Mainnet).Sign(filledList).Blob);
            Assert.AreEqual("tesSUCCESS", Result(listed), listed.ToJsonString());

            JsonObject filled = await client.Autofill(Payment(sender, receiver), AutofillOptions.MultisignedBy(count));
            long fee = Fee(filled);
            Assert.AreEqual(BaseFee * (1 + count), fee);
            JsonObject cheaper = filled.DeepClone().AsObject();
            cheaper["Fee"] = (fee - 1).ToString(CultureInfo.InvariantCulture);
            JsonNode refused = await XahauStand.SubmitBlobAsync(Multisigned(cheaper, keys));
            JsonNode accepted = await XahauStand.SubmitBlobAsync(Multisigned(filled, keys));

            Report($"{count} signers", fee, refused);
            Assert.AreEqual("telINSUF_FEE_P", Result(refused), refused.ToJsonString());
            AssertTaken(accepted, fee);
        }

        /// <summary>Free once with the master key, until the account receives XAH again (SetRegularKey.cpp:28-48).</summary>
        [TestMethod]
        public async Task TestISetRegularKey_IsFreeWithTheMasterKeyOnly()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey master = LedgerKey.FromSeed(account.Secret);
            using LedgerKey regular = LedgerKey.FromEntropy(Enumerable.Repeat((byte)9, 16).ToArray(), "ed25519");
            JsonObject change = new()
            {
                ["TransactionType"] = "SetRegularKey",
                ["Account"] = account.Address,
                ["RegularKey"] = regular.DerivedAddress,
            };

            long withRegularKey = Fee(await client.Autofill(change, AutofillOptions.SignedBy(regular)));
            JsonObject filled = await client.Autofill(change, AutofillOptions.SignedBy(master));
            JsonNode accepted = await XahauStand.SubmitBlobAsync(new XahauWallet(master, XahauNetwork.Mainnet).Sign(filled).Blob);
            long again = Fee(await client.Autofill(change, AutofillOptions.SignedBy(master)));

            Report("SetRegularKey, master key", Fee(filled), null);
            Report("SetRegularKey, regular key", withRegularKey, null);
            Report("SetRegularKey, master key again", again, null);
            Assert.AreEqual(BaseFee, withRegularKey);
            Assert.AreEqual(0, Fee(filled));
            AssertTaken(accepted, 0);
            Assert.AreEqual(BaseFee, again);
        }

        [TestMethod]
        public async Task TestISetHook_PaysForEachByteOfCode()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(account.Secret);
            JsonObject install = new()
            {
                ["TransactionType"] = "SetHook",
                ["Account"] = account.Address,
                ["Hooks"] = new JsonArray(new JsonObject
                {
                    ["Hook"] = new JsonObject
                    {
                        ["CreateCode"] = Convert.ToHexString(HookFixture.State.Code),
                        ["HookOn"] = new string('0', 64),
                        ["HookNamespace"] = HookFixtures.Namespace,
                        ["HookApiVersion"] = 0,
                    },
                }),
            };

            JsonObject filled = await client.Autofill(install, AutofillOptions.SignedBy(key));
            JsonNode accepted = await XahauStand.SubmitBlobAsync(new XahauWallet(key, XahauNetwork.Mainnet).Sign(filled).Blob);

            Report("SetHook", Fee(filled), null);
            Assert.AreEqual(BaseFee + 500 * HookFixture.State.Code.Length, Fee(filled));
            AssertTaken(accepted, Fee(filled));
        }

        /// <summary>The account does not exist, so it has neither a number nor anything to pay with.</summary>
        [TestMethod]
        public async Task TestIFirstImport_CreatesTheAccountForNothing()
        {
            const uint standNetwork = 21337;
            JsonObject proposed = await XahauStand.CallAsync("wallet_propose", new JsonObject { ["key_type"] = "secp256k1" });
            string address = proposed["account_id"]!.GetValue<string>();
            string secret = proposed["master_seed"]!.GetValue<string>();
            JsonObject inner = XpopFixtures.Sign(
                new JsonObject
                {
                    ["TransactionType"] = "SetRegularKey",
                    ["Account"] = address,
                    ["RegularKey"] = Genesis,
                    ["Sequence"] = 7,
                    ["Fee"] = "12",
                    ["OperationLimit"] = standNetwork,
                },
                secret);
            JsonObject import = new()
            {
                ["TransactionType"] = "Import",
                ["Account"] = address,
                ["Blob"] = XpopFixtures.Create(inner, "tesSUCCESS"),
            };
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(secret);

            JsonObject filled = await client.Autofill(import, AutofillOptions.SignedBy(key));
            JsonNode accepted = await XahauStand.SubmitBlobAsync(new XahauWallet(key, XahauNetwork.Mainnet).Sign(filled).Blob);

            Report("first Import", Fee(filled), null);
            Assert.AreEqual(0u, filled["Sequence"]!.GetValue<uint>());
            Assert.AreEqual(0, Fee(filled));
            AssertTaken(accepted, 0);
            Assert.AreEqual(Genesis, (await XahauStand.AccountAsync(address))["RegularKey"]!.GetValue<string>());
        }

        /// <summary>The open ledger is what counts: the first of the two is not validated yet when the second is filled in.</summary>
        [TestMethod]
        public async Task TestISecondTransaction_GetsTheNextNumberAtOnce()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(5_000_000);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(sender.Secret);
            XahauWallet wallet = new(key, XahauNetwork.Mainnet);
            JsonObject payment = Payment(sender, receiver);

            JsonObject first = await client.Autofill(payment, AutofillOptions.SignedBy(key));
            await client.Request<JsonElement>("submit", new JsonObject { ["tx_blob"] = wallet.Sign(first).Blob }).WaitAsync(Limit);
            JsonObject second = await client.Autofill(payment, AutofillOptions.SignedBy(key));
            JsonNode result = await XahauStand.SubmitBlobAsync(wallet.Sign(second).Blob);

            Assert.AreEqual(first["Sequence"]!.GetValue<uint>() + 1, second["Sequence"]!.GetValue<uint>());
            AssertTaken(result, BaseFee);
        }

        private static JsonObject Payment(TestAccount sender, TestAccount receiver) => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = sender.Address,
            ["Destination"] = receiver.Address,
            ["Amount"] = "1000000",
        };

        private static string Multisigned(JsonObject transaction, IEnumerable<LedgerKey> keys) => XahauWallet.Combine(
            keys.Select(key => new XahauWallet(key, XahauNetwork.Mainnet).SignFor(transaction).Blob).ToArray()).Blob;

        /// <summary>What the first hook of an account costs each time it runs.</summary>
        private static async Task<long> HookFeeAsync(IXahauClient client, TestAccount account)
        {
            HookEntry hooks = (HookEntry)await EntryAsync(client, XahauLedgerEntrySelector.Hook(account.Address));
            HookDefinitionEntry definition = (HookDefinitionEntry)await EntryAsync(
                client, XahauLedgerEntrySelector.HookDefinition(hooks.Hooks![0].HookHash!));
            Assert.IsTrue(definition.Fee!.TryGetDrops(out long drops));
            Assert.IsTrue(drops > 0, "a hook that costs nothing proves nothing");
            return drops;
        }

        private static async Task<XahauLedgerEntry> EntryAsync(IXahauClient client, XahauLedgerEntrySelector selector)
            => (await client.Request<LedgerEntryResponse>(new LedgerEntryRequest { Selector = selector }).WaitAsync(Limit))
                .Result.Entry!;

        private static long Fee(JsonObject transaction)
            => long.Parse(transaction["Fee"]!.GetValue<string>(), CultureInfo.InvariantCulture);

        private static string Result(JsonNode submitted) => submitted["engine_result"]!.GetValue<string>();

        private static void AssertTaken(JsonNode submitted, long fee)
        {
            Assert.AreEqual("tesSUCCESS", Result(submitted), submitted.ToJsonString());
            Assert.IsTrue(submitted["validated"]!.GetValue<bool>());
            Assert.AreEqual(fee.ToString(CultureInfo.InvariantCulture), submitted["tx_json"]!["Fee"]!.GetValue<string>());
        }

        /// <summary>For the log of the run.</summary>
        private static void Report(string kind, long fee, JsonNode? oneDropLess)
            => Console.WriteLine($"FEE | {kind} | {fee} | {(oneDropLess is null ? "-" : Result(oneDropLess))}");
    }
}
