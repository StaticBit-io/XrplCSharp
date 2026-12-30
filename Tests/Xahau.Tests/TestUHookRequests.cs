using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary><c>SetHook</c> and what each operation writes.</summary>
    [TestClass]
    public class TestUHookRequests
    {
        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);

        private static readonly byte[] Module = { 0, 0x61, 0x73, 0x6D, 1, 0, 0, 0 };
        private static readonly string ModuleHex = Convert.ToHexString(Module);
        private static readonly HookNamespace Space = HookNamespace.Parse(WalletTransactions.Hash);
        private static readonly HookMask Payments = HookMask.RunOn(XahauTransactionType.Payment);
        private static readonly HookMask Invokes = HookMask.RunOn(XahauTransactionType.Invoke);

        private static readonly IReadOnlyList<HookParameter> Parameters =
            [new HookParameter { HookParameterName = "4E", HookParameterValue = "56" }];

        private static readonly IReadOnlyList<HookGrant> Grants = [new HookGrant { HookHash = WalletTransactions.Hash }];

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new SetHook
            {
                Account = Key.DerivedAddress,
                Hooks =
                [
                    HookOperation.Create(Module, Space, Payments, Parameters, Grants, Invokes, collect: true),
                    HookOperation.Keep(),
                    HookOperation.Install(
                        WalletTransactions.Hash, HookTriggers.ByDirection(Payments, Invokes), Space, replaceExisting: true),
                    HookOperation.Update(collect: false, triggers: Payments, parameters: [], grants: []),
                    HookOperation.Delete(),
                    HookOperation.ClearNamespace(Space),
                ],
            },
        ];

        private static string Json(SetHookEntry entry)
            => new SetHook { Account = Key.DerivedAddress, Hooks = [entry] }.ToJson()["Hooks"]![0]!["Hook"]!.ToJsonString();

        private static void AssertJson(string expected, SetHookEntry entry)
            => Assert.IsTrue(
                JsonNode.DeepEquals(JsonNode.Parse(expected.Replace('\'', '"')), JsonNode.Parse(Json(entry))), Json(entry));

        [TestMethod]
        public void TestUEachOperation_WritesItsFieldsAndNoOther()
        {
            string created = $"'CreateCode':'{ModuleHex}','HookNamespace':'{Space}','HookApiVersion':0";
            // Flags are written also when there is none: a definition that exists would give its own to what has none.
            AssertJson($"{{{created},'HookOn':'{Payments}','Flags':0}}", HookOperation.Create(Module, Space, Payments));
            AssertJson(
                $"{{{created},'HookOnIncoming':'{Payments}','HookOnOutgoing':'{Invokes}','Flags':0}}",
                HookOperation.Create(Module, Space, HookTriggers.ByDirection(incoming: Payments, outgoing: Invokes)));
            AssertJson(
                $"{{{created},'HookOn':'{Payments}','HookCanEmit':'{Invokes}','Flags':7}}",
                HookOperation.Create(
                    Module, Space, Payments, canEmit: Invokes, collect: true, replaceExisting: true, deleteReplacedState: true));
            AssertJson($"{{'HookHash':'{WalletTransactions.Hash}'}}", HookOperation.Install(WalletTransactions.Hash));
            AssertJson(
                $"{{'HookHash':'{WalletTransactions.Hash}','Flags':1}}",
                HookOperation.Install(WalletTransactions.Hash, replaceExisting: true));
            AssertJson(
                $"{{'HookHash':'{WalletTransactions.Hash}','Flags':0}}",
                HookOperation.Install(WalletTransactions.Hash, collect: false));
            AssertJson($"{{'HookOn':'{Payments}','Flags':0}}", HookOperation.Update(collect: false, triggers: Payments));
            AssertJson($"{{'HookNamespace':'{Space}','Flags':0}}", HookOperation.Update(collect: false, hookNamespace: Space));
            AssertJson(
                "{'HookParameters':[],'HookGrants':[],'Flags':0}",
                HookOperation.Update(collect: false, parameters: [], grants: []));
            AssertJson("{'Flags':4}", HookOperation.Update(collect: true));
            AssertJson("{'Flags':0}", HookOperation.Update(collect: false));
            AssertJson("{'CreateCode':'','Flags':1}", HookOperation.Delete());
            AssertJson("{'CreateCode':'','Flags':3}", HookOperation.Delete(deleteState: true));
            AssertJson($"{{'HookNamespace':'{Space}','Flags':2}}", HookOperation.ClearNamespace(Space));
            AssertJson("{}", HookOperation.Keep());
        }

        /// <summary>Every operation is one that the wallet signs, on the main network too.</summary>
        [TestMethod]
        public void TestUEachOperation_PassesTheRules()
        {
            SetHookEntry[] entries =
            {
                HookOperation.Create(Module, Space, HookTriggers.ByDirection(Payments, Invokes), Parameters, Grants),
                HookOperation.Install(WalletTransactions.Hash, parameters: Parameters, collect: true),
                HookOperation.Update(collect: false, parameters: [new HookParameter { HookParameterName = "4E" }]),
                HookOperation.Update(collect: false),
                HookOperation.Delete(),
                HookOperation.ClearNamespace(Space),
            };
            foreach (SetHookEntry entry in entries)
            {
                XahauWallet.Check(
                    new SetHook { Account = Key.DerivedAddress, Hooks = HookOperation.AtPositions((3, entry)) },
                    XahauNetwork.Mainnet);
            }
        }

        [TestMethod]
        public void TestUAtPositions_LeavesEveryOtherPositionEmpty()
        {
            SetHookEntry ninth = HookOperation.Delete();
            SetHookEntry second = HookOperation.Delete(deleteState: true);

            IReadOnlyList<SetHookEntry> hooks = HookOperation.AtPositions((9, ninth), (2, second));

            Assert.AreEqual(10, hooks.Count);
            Assert.AreSame(second, hooks[2]);
            Assert.AreSame(ninth, hooks[9]);
            Assert.IsTrue(hooks.Where((_, position) => position is not (2 or 9)).All(entry => entry.IsEmpty));
            Assert.AreEqual(1, HookOperation.AtPositions((0, ninth)).Count);
            Assert.ThrowsExactly<ArgumentException>(() => HookOperation.AtPositions());
            Assert.ThrowsExactly<ArgumentException>(() => HookOperation.AtPositions((10, ninth)));
            Assert.ThrowsExactly<ArgumentException>(() => HookOperation.AtPositions((-1, ninth)));
            Assert.ThrowsExactly<ArgumentException>(() => HookOperation.AtPositions((1, ninth), (1, second)));
        }

        [TestMethod]
        public void TestUOperations_ThatWouldDoSomethingElseAreRefused()
        {
            Assert.ThrowsExactly<ArgumentException>(() => HookOperation.Create(Array.Empty<byte>(), Space, Payments));
            Assert.ThrowsExactly<ArgumentException>(
                () => HookOperation.Create(Module, Space, Payments, deleteReplacedState: true));
            Assert.ThrowsExactly<ArgumentException>(
                () => HookOperation.Install(WalletTransactions.Hash, deleteReplacedState: true));
            Assert.ThrowsExactly<ArgumentNullException>(() => { HookTriggers _ = (HookMask)null!; });
        }

        /// <summary>An update cannot keep the flags, so the caller has to say what they are to be.</summary>
        [TestMethod]
        public void TestUUpdate_AsksForCollect()
        {
            System.Reflection.ParameterInfo collect = typeof(HookOperation).GetMethod(nameof(HookOperation.Update))!
                .GetParameters()
                .Single(parameter => parameter.Name == "collect");

            Assert.AreEqual(typeof(bool), collect.ParameterType);
            Assert.IsFalse(collect.HasDefaultValue);
        }

        /// <summary>
        /// The node answers for the last namespace only that a <c>SetHook</c> deletes, so <c>tesSUCCESS</c> could leave state
        /// of an earlier one behind. A transaction with more than one is not signed.
        /// </summary>
        [TestMethod]
        [DataRow("{'HookNamespace':'@one','Flags':2}", "{'HookNamespace':'@two','Flags':2}")]
        [DataRow("{'CreateCode':'','Flags':3}", "{'CreateCode':'','Flags':3}")]
        [DataRow("{'CreateCode':'','Flags':3}", "{'HookNamespace':'@one','Flags':2}")]
        [DataRow("{'HookHash':'@one','Flags':3}", "{'HookNamespace':'@one','Flags':2}")]
        [DataRow("{'CreateCode':'0061736D01000000','HookNamespace':'@one','HookApiVersion':0,'HookOn':'@one','Flags':3}", "{'CreateCode':'','Flags':3}")]
        public void TestUTwoDeletionsOfState_AreNotSignedTogether(string first, string second)
        {
            XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(
                () => Wallet.Sign(TwoPositions(first, second)));

            Assert.AreEqual("Hooks[1].Hook.Flags", error.Path);
            StringAssert.Contains(error.Message, "one transaction for each");
        }

        [TestMethod]
        [DataRow("{'HookNamespace':'@one','Flags':2}", "{'HookNamespace':'@one','Flags':2}")]
        [DataRow("{'CreateCode':'','Flags':3}", "{'CreateCode':'','Flags':1}")]
        // Without hsfOVERRIDE nothing is replaced, so nothing is deleted.
        [DataRow("{'HookHash':'@one','Flags':2}", "{'HookNamespace':'@two','Flags':2}")]
        public void TestUOneDeletionOfState_IsSigned(string first, string second)
            => Wallet.Sign(TwoPositions(first, second));

        private static JsonObject TwoPositions(string first, string second)
        {
            string Hook(string json) => "{\"Hook\":" + json.Replace('\'', '"')
                .Replace("@one", WalletTransactions.Hash)
                .Replace("@two", new string('0', 63) + "1") + "}";
            JsonObject transaction = new SetHook
            {
                Account = Key.DerivedAddress,
                Hooks = [HookOperation.Keep()],
                Fee = XahauAmount.Native(12),
                Sequence = 1,
                NetworkId = 21337,
            }.ToJson();
            transaction["Hooks"] = JsonNode.Parse($"[{Hook(first)},{Hook(second)}]");
            return transaction;
        }

        /// <summary>
        /// The content of code is looked at where it is signed, whatever it came from: that it is a module, and nothing more.
        /// </summary>
        [TestMethod]
        [DataRow("00")]
        [DataRow("0061736E01000000")]
        [DataRow("2862696E617279")]
        public void TestUCodeThatIsNoModule_IsNotSigned(string code)
        {
            JsonObject transaction = new SetHook
            {
                Account = Key.DerivedAddress,
                Hooks = [HookOperation.Create(Module, Space, Payments)],
                Fee = XahauAmount.Native(12),
                Sequence = 1,
                NetworkId = 21337,
            }.ToJson();
            transaction["Hooks"]![0]!["Hook"]!["CreateCode"] = code;

            XahauTransactionException error = Assert.ThrowsExactly<XahauTransactionException>(() => Wallet.Sign(transaction));
            Assert.AreEqual("Hooks[0].Hook.CreateCode", error.Path);
        }

        /// <summary>The main network has no <c>NamedHooks</c>; another network decides for itself.</summary>
        [TestMethod]
        public void TestUHookName_IsRefusedForTheMainNetworkOnly()
        {
            SetHook named = new()
            {
                Account = Key.DerivedAddress,
                Hooks = [new SetHookEntry { HookHash = WalletTransactions.Hash, HookName = "6E616D65" }],
            };

            Assert.ThrowsExactly<XahauTransactionException>(() => XahauWallet.Check(named, XahauNetwork.Mainnet));
            XahauWallet.Check(named, XahauNetwork.Testnet);
        }
    }
}
