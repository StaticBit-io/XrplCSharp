using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.AddressCodec;

namespace Xahau.Tests
{
    /// <summary>
    /// Every id against a real object of Xahau. The id is computed from the object's own fields; where an object does
    /// not say what it was made from, from the metadata that wrote it or the transaction that created it. Fixed values
    /// were read from the public nodes xahau.network (mainnet) and xahau-test.net (testnet) with the ledger named.
    /// </summary>
    [TestClass]
    public class TestULedgerIds
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Hash = "AD2B6C27E41D6F38053FBE4E4BCC737039DCEF5601381DE498AB3CDD9A3AE5C9";
        private const string Key = "ED42AEC58B701EEBB77356FFFEC26F83C1F0407263530F068C7C73D392C7E06FD1";

        /// <summary>A ledger object as a vector shows it: whole, or as the metadata of a transaction left it.</summary>
        private sealed record Entry(string Type, string Id, JsonObject Fields, string? Transaction)
        {
            public string Text(string field) => Fields[field]!.GetValue<string>();

            public uint Number(string field) => Fields[field]!.GetValue<uint>();
        }

        private static readonly Lazy<IReadOnlyList<Entry>> Objects = new(() => Read("entry.json")
            .Select(line => new Entry(
                line["type"]!.GetValue<string>(), line["json"]!["index"]!.GetValue<string>(), line["json"]!.AsObject(), null))
            .ToList());

        private static readonly Lazy<IReadOnlyList<Entry>> Nodes = new(() => Read("meta.json").SelectMany(Affected).ToList());

        private static readonly Lazy<IReadOnlyDictionary<string, JsonObject>> Transactions = new(() => Read("tx.json")
            .ToDictionary(line => line["hash"]!.GetValue<string>(), line => line["json"]!.AsObject()));

        /// <summary>Every account and namespace the metadata shows together: what a HookState does not say.</summary>
        private static readonly Lazy<IReadOnlyList<(string Account, string Namespace)>> Namespaces = new(() => Nodes.Value
            .Where(node => node.Type == "AccountRoot" && node.Fields.ContainsKey("HookNamespaces"))
            .SelectMany(node => node.Fields["HookNamespaces"]!.AsArray()
                .Select(ns => (node.Text("Account"), ns!.GetValue<string>())))
            .Distinct()
            .ToList());

        [TestMethod]
        public void TestUAccountRoot_OfEveryVector()
            => AssertIds("AccountRoot", 20, 382, o => o.Fields.ContainsKey("Account")
                ? LedgerIds.AccountRoot(o.Text("Account"))
                : null);

        [TestMethod]
        public void TestUOffer_OfEveryVector()
            => AssertIds("Offer", 12, 21, o => LedgerIds.Offer(o.Text("Account"), o.Number("Sequence")));

        [TestMethod]
        public void TestUOffer_OfATimeSequencedTransactionIsNumberedByItsId()
            // mainnet, ledger 24709054: the OfferCreate has Sequence 0, and so has the offer.
            => Assert.AreEqual(
                "001C5AB976E8AF890CFF8BAB77F1B902EEA289672C324B4A5512DB1710EE682F",
                LedgerIds.Offer(
                    "rRLPRi86xXjq8QmuvcpUfN6dg3etmCNHT",
                    "4AD216039B442D592D6CA029AB7FE1A6866FF8E27EAFBF329DEBE87AF5CE0659"));

        [TestMethod]
        public void TestURippleState_OfEveryVector()
            => AssertIds("RippleState", 20, 57, o =>
            {
                string low = o.Fields["LowLimit"]!["issuer"]!.GetValue<string>();
                string high = o.Fields["HighLimit"]!["issuer"]!.GetValue<string>();
                string currency = o.Fields["Balance"]!["currency"]!.GetValue<string>();
                string id = LedgerIds.RippleState(low, high, currency);
                Assert.AreEqual(id, LedgerIds.RippleState(high, low, currency), "The order of the accounts.");
                return id;
            });

        [TestMethod]
        public void TestURippleState_TakesXrpAsAnOrdinaryCode()
            => Assert.AreEqual(
                LedgerIds.RippleState(Account, "rrrrrrrrrrrrrrrrrrrrBZbvji", "XRP"),
                LedgerIds.RippleState(Account, "rrrrrrrrrrrrrrrrrrrrBZbvji", "0000000000000000000000005852500000000000"));

        [TestMethod]
        [DataRow("XAH")]
        [DataRow("xaH")]
        [DataRow("0000000000000000000000000000000000000000")]
        [DataRow("0000000000000000000000005841480000000000")]
        [DataRow("US")]
        [DataRow("US D")]
        [DataRow("USDC")]
        [DataRow("000000000000000000000000555344000000000")]
        public void TestURippleState_RefusesTheNativeCurrencyAndWhatIsNoCode(string currency)
            => AssertRefuses("currency", () => LedgerIds.RippleState(Account, "rrrrrrrrrrrrrrrrrrrrBZbvji", currency));

        [TestMethod]
        public void TestUSignerList_OfEveryVector()
        {
            // A SignerList does not name its account: the SignerListSet that wrote it does.
            AssertIds("SignerList", 2, 2, o => LedgerIds.SignerList(
                Transactions.Value[o.Transaction ?? o.Text("PreviousTxnID")]["Account"]!.GetValue<string>()));
        }

        [TestMethod]
        public void TestUEscrow_OfEveryVector()
        {
            // An Escrow has no Sequence: the EscrowCreate has it, and whatever ends the escrow repeats it.
            AssertIds("Escrow", 2, 4, o =>
            {
                JsonObject transaction = Transactions.Value[o.Transaction ?? o.Text("PreviousTxnID")];
                return transaction["TransactionType"]!.GetValue<string>() == "EscrowCreate"
                    ? LedgerIds.Escrow(transaction["Account"]!.GetValue<string>(), transaction["Sequence"]!.GetValue<uint>())
                    : LedgerIds.Escrow(transaction["Owner"]!.GetValue<string>(), transaction["OfferSequence"]!.GetValue<uint>());
            });
        }

        [TestMethod]
        public void TestUPayChannel_OfARealChannel()
            // testnet, ledger 15206589: the PaymentChannelCreate AD2B6C27 has Sequence 851449256.
            => Assert.AreEqual(
                "001415F38FC7EC68DCC6FE1E80F3EB305FCDC7862A26A42ACFE16EE44322B6F6",
                LedgerIds.PayChannel("rNEwR9Kb2yTL3RqniNj7xvc5YhpuqiPieR", "rEwpJyzNbv6jVK9nUAMZFSVocjmhG8w7ZQ", 851449256u));

        /// <summary>
        /// No escrow or channel of an emitted or time-sequenced transaction was found, so these two are checked
        /// against the formula only: the parts of the sequence form with the 32 bytes of the id in place of the 4.
        /// </summary>
        [TestMethod]
        public void TestUEscrowAndPayChannel_OfATransactionId()
        {
            byte[] account = XrplCodec.DecodeAccountID(Account);
            byte[] destination = XrplCodec.DecodeAccountID("rrrrrrrrrrrrrrrrrrrrBZbvji");
            byte[] transaction = Convert.FromHexString(Hash);

            Assert.AreEqual(Sha512Half([0, (byte)'u'], account, transaction), LedgerIds.Escrow(Account, Hash));
            Assert.AreEqual(
                Sha512Half([0, (byte)'x'], account, destination, transaction),
                LedgerIds.PayChannel(Account, "rrrrrrrrrrrrrrrrrrrrBZbvji", Hash));
        }

        [TestMethod]
        public void TestUHook_OfEveryVector()
            => AssertIds("Hook", 11, 12, o => LedgerIds.Hook(o.Text("Account")));

        [TestMethod]
        public void TestUHookDefinition_OfEveryVector()
            => AssertIds("HookDefinition", 4, 7, o => LedgerIds.HookDefinition(o.Text("HookHash")));

        [TestMethod]
        public void TestUHookState_OfTheVectors()
        {
            // A HookState names neither its account nor its namespace: both are taken from what the AccountRoots show,
            // and the pair must be the one that gives the id. One object of entry.json is of a pair no metadata shows.
            AssertIds("HookState", 19, 731, o => o.Fields.ContainsKey("HookStateKey")
                ? Namespaces.Value
                    .Select(pair => LedgerIds.HookState(pair.Account, o.Text("HookStateKey"), pair.Namespace))
                    .FirstOrDefault(id => id == o.Id)
                : null);
        }

        [TestMethod]
        public void TestUHookStateDirectory_OfTheVectors()
        {
            HashSet<string> directories = Namespaces.Value
                .Select(pair => LedgerIds.HookStateDirectory(pair.Account, pair.Namespace))
                .ToHashSet();

            List<Entry> found = Nodes.Value.Concat(Objects.Value)
                .Where(o => o.Type == "DirectoryNode" && directories.Contains(o.Id))
                .ToList();

            Assert.AreEqual(6, found.Count, "First pages of state directories in the vectors.");
            foreach (Entry o in found)
                Assert.AreEqual(o.Id, o.Text("RootIndex"));
        }

        [TestMethod]
        public void TestUEmittedTransaction_OfEveryVector()
            => AssertIds("EmittedTxn", 20, 66, o =>
            {
                string blob = XahauProtocol.Codec.Encode(o.Fields["EmittedTxn"]!.DeepClone());
                // The id of a transaction: the prefix "TXN", a zero byte, then its bytes.
                return LedgerIds.EmittedTransaction(Sha512Half([0x54, 0x58, 0x4E, 0x00], Convert.FromHexString(blob)));
            });

        [TestMethod]
        public void TestUEmittedDirectory_OfTheVectors()
        {
            string id = LedgerIds.EmittedDirectory();

            Assert.AreEqual(1, Objects.Value.Count(o => o.Type == "DirectoryNode" && o.Id == id));
            Assert.AreEqual(15, Nodes.Value.Count(o => o.Type == "DirectoryNode" && o.Id == id));
        }

        [TestMethod]
        public void TestUUriToken_OfEveryVector()
            => AssertIds("URIToken", 20, 109, o => LedgerIds.UriToken(o.Text("Issuer"), Convert.FromHexString(o.Text("URI"))));

        [TestMethod]
        public void TestUImportVlSequence_OfARealObject()
            // mainnet, ledger 28046615.
            => Assert.AreEqual(
                "EBDBB4A50AE86C6978EA990494FB64AF5B495BDD514557437A73AA3AFE6EEA31",
                LedgerIds.ImportVlSequence(Key));

        [TestMethod]
        public void TestUUnlReport_OfEveryVector()
            => AssertIds("UNLReport", 1, 17, _ => LedgerIds.UnlReport());

        [TestMethod]
        public void TestURandom_OfEveryVector()
            => AssertIds("Random", 1, 20, _ => LedgerIds.Random());

        [TestMethod]
        public void TestUCron_OfEveryVector()
            => AssertIds("Cron", 2, 6, o => LedgerIds.Cron(o.Number("StartTime"), o.Text("Owner")));

        /// <summary>No object is without an owner, so this form is checked against the formula only.</summary>
        [TestMethod]
        public void TestUCron_WithoutAnAccountEndsInZeros()
        {
            const uint Time = 852851201;
            string id = LedgerIds.Cron(Time, null);

            string shared = Sha512Half([0, (byte)'L']).Substring(0, 16);
            Assert.AreEqual(shared + "32D57A01" + new string('0', 40), id);
            Assert.AreEqual(id.Substring(0, 24), LedgerIds.Cron(Time, Account).Substring(0, 24));
        }

        [TestMethod]
        public void TestUCron_IdsGrowWithTime()
        {
            uint[] times = { 0, 1, 255, 256, 65535, 65536, 852851201, 852851202, int.MaxValue, 0x80000000, uint.MaxValue };
            string[] accounts = { Account, "rrrrrrrrrrrrrrrrrrrrBZbvji", "rEvernodee8dJLaFsujS6q1EiXvZYmHXr8" };

            List<string> previous = new List<string>();
            foreach (uint time in times)
            {
                string bound = LedgerIds.Cron(time, null);
                List<string> ids = accounts.Select(account => LedgerIds.Cron(time, account)).ToList();
                foreach (string id in ids)
                    Assert.IsTrue(string.CompareOrdinal(bound, id) < 0, $"{time}: an owner's id is below the bound.");
                foreach (string earlier in previous)
                    Assert.IsTrue(string.CompareOrdinal(earlier, bound) < 0, $"{time}: not above the earlier times.");
                previous = ids;
            }
        }

        [TestMethod]
        public void TestUAppLoader_OfARealObject()
            // testnet, ledger 15206663.
            => Assert.AreEqual(
                "00EE4B5E0C0CDF5B0427B37A72784F2D942761028C2F47B9E483374B71DC0607",
                LedgerIds.AppLoader("rEUfunMEBAdqSXB7YvGd8XtxUbBp8BJUFF"));

        [TestMethod]
        public void TestUManifest_OfARealObject()
            // mainnet, ledger 28046638.
            => Assert.AreEqual(
                "12CBAC2446416FC3DEE2A73C0F00E39E34C9E1E9CB5735DCAD389AD289F001D9",
                LedgerIds.Manifest("ED6CFF6624F5E203BF65B1ACE3EED8828736D8AB7692208D887E52115044298775"));

        [TestMethod]
        public void TestUManifestDirectory_OfTheRealDirectory()
            // mainnet, ledger 28046615: the DirectoryNode that lists the manifest above.
            => Assert.AreEqual(
                "6B18374C4AAEA9B81DA163DF57AE1FE0F5E27FBEAB1BD15DA30AACF50952692C",
                LedgerIds.ManifestDirectory());

        [TestMethod]
        public void TestUIds_TakeHexOfEitherCase()
        {
            Assert.AreEqual(LedgerIds.HookDefinition(Hash), LedgerIds.HookDefinition(Hash.ToLowerInvariant()));
            Assert.AreEqual(LedgerIds.Manifest(Key), LedgerIds.Manifest(Key.ToLowerInvariant()));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTi")]
        [DataRow("X7AcgcsBL6XDcUb289X4mJ8djcdyKaB5hJDWMArnXr61cqZ")]
        [DataRow("nHUon2tpyJEHHYGmxqeGu37cvPYHzrMtUNQFVdCgGNvEkjmCpTqK")]
        public void TestUIds_RefuseWhatIsNoClassicAddress(string address)
        {
            AssertRefuses("account", () => LedgerIds.AccountRoot(address));
            AssertRefuses("account", () => LedgerIds.SignerList(address));
            AssertRefuses("account", () => LedgerIds.Offer(address, 1u));
            AssertRefuses("account", () => LedgerIds.Offer(address, Hash));
            AssertRefuses("account1", () => LedgerIds.RippleState(address, Account, "USD"));
            AssertRefuses("account2", () => LedgerIds.RippleState(Account, address, "USD"));
            AssertRefuses("account", () => LedgerIds.Escrow(address, 1u));
            AssertRefuses("account", () => LedgerIds.Escrow(address, Hash));
            AssertRefuses("account", () => LedgerIds.PayChannel(address, Account, 1u));
            AssertRefuses("destination", () => LedgerIds.PayChannel(Account, address, 1u));
            AssertRefuses("account", () => LedgerIds.PayChannel(address, Account, Hash));
            AssertRefuses("destination", () => LedgerIds.PayChannel(Account, address, Hash));
            AssertRefuses("account", () => LedgerIds.Hook(address));
            AssertRefuses("account", () => LedgerIds.HookState(address, Hash, Hash));
            AssertRefuses("account", () => LedgerIds.HookStateDirectory(address, Hash));
            AssertRefuses("issuer", () => LedgerIds.UriToken(address, new byte[] { 1 }));
            AssertRefuses("account", () => LedgerIds.Cron(1, address));
            AssertRefuses("account", () => LedgerIds.AppLoader(address));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("AD2B6C27E41D6F38053FBE4E4BCC737039DCEF5601381DE498AB3CDD9A3AE5")]
        [DataRow("AD2B6C27E41D6F38053FBE4E4BCC737039DCEF5601381DE498AB3CDD9A3AE5C900")]
        [DataRow("AD2B6C27E41D6F38053FBE4E4BCC737039DCEF5601381DE498AB3CDD9A3AE5CZ")]
        public void TestUIds_RefuseAHashOrKeyOfTheWrongForm(string hex)
        {
            AssertRefuses("transactionId", () => LedgerIds.Offer(Account, hex));
            AssertRefuses("transactionId", () => LedgerIds.Escrow(Account, hex));
            AssertRefuses("transactionId", () => LedgerIds.PayChannel(Account, Account, hex));
            AssertRefuses("hookHash", () => LedgerIds.HookDefinition(hex));
            AssertRefuses("key", () => LedgerIds.HookState(Account, hex, Hash));
            AssertRefuses("ns", () => LedgerIds.HookState(Account, Hash, hex));
            AssertRefuses("ns", () => LedgerIds.HookStateDirectory(Account, hex));
            AssertRefuses("id", () => LedgerIds.EmittedTransaction(hex));
            AssertRefuses("publicKey", () => LedgerIds.ImportVlSequence(hex));
            AssertRefuses("publicKey", () => LedgerIds.Manifest(hex));
        }

        [TestMethod]
        public void TestUIds_RefuseAKeyThatIsNoPublicKey()
        {
            // 32 bytes, and 33 that start as no key does.
            foreach (string key in new[] { Hash, "01" + Hash })
            {
                AssertRefuses("publicKey", () => LedgerIds.ImportVlSequence(key));
                AssertRefuses("publicKey", () => LedgerIds.Manifest(key));
            }
        }

        [TestMethod]
        public void TestUIds_RefuseNullByName()
        {
            AssertNull("account", () => LedgerIds.AccountRoot(null!));
            AssertNull("account", () => LedgerIds.Offer(null!, 1u));
            AssertNull("transactionId", () => LedgerIds.Offer(Account, null!));
            AssertNull("account1", () => LedgerIds.RippleState(null!, Account, "USD"));
            AssertNull("account2", () => LedgerIds.RippleState(Account, null!, "USD"));
            AssertNull("currency", () => LedgerIds.RippleState(Account, Account, null!));
            AssertNull("destination", () => LedgerIds.PayChannel(Account, null!, 1u));
            AssertNull("hookHash", () => LedgerIds.HookDefinition(null!));
            AssertNull("key", () => LedgerIds.HookState(Account, null!, Hash));
            AssertNull("ns", () => LedgerIds.HookState(Account, Hash, null!));
            AssertNull("id", () => LedgerIds.EmittedTransaction(null!));
            AssertNull("issuer", () => LedgerIds.UriToken(null!, new byte[] { 1 }));
            AssertNull("uri", () => LedgerIds.UriToken(Account, null!));
            AssertNull("publicKey", () => LedgerIds.ImportVlSequence(null!));
            AssertNull("publicKey", () => LedgerIds.Manifest(null!));
            AssertNull("account", () => LedgerIds.AppLoader(null!));
        }

        private static void AssertRefuses(string parameter, Func<string> id)
            => Assert.AreEqual(parameter, Assert.ThrowsExactly<ArgumentException>(() => id()).ParamName);

        private static void AssertNull(string parameter, Func<string> id)
            => Assert.AreEqual(parameter, Assert.ThrowsExactly<ArgumentNullException>(() => id()).ParamName);

        /// <summary>
        /// Computes the id of every vector of a type and asserts how many of each file gave the object's own.
        /// <paramref name="compute"/> returns <c>null</c> for a vector that lacks what the id is made from.
        /// </summary>
        private static void AssertIds(string type, int objects, int nodes, Func<Entry, string?> compute)
        {
            foreach ((IReadOnlyList<Entry> entries, int expected, string file) in new[]
            {
                (Objects.Value, objects, "entry.json"),
                (Nodes.Value, nodes, "meta.json"),
            })
            {
                int checkedCount = 0;
                foreach (Entry entry in entries.Where(e => e.Type == type))
                {
                    if (compute(entry) is not string id)
                        continue;
                    Assert.AreEqual(entry.Id, id, $"{type} in {file}");
                    checkedCount++;
                }
                Assert.AreEqual(expected, checkedCount, $"{type} checked in {file}.");
            }
        }

        private static IEnumerable<Entry> Affected(JsonNode line)
        {
            string transaction = line["hash"]!.GetValue<string>();
            foreach (JsonNode? affected in line["json"]!["AffectedNodes"]!.AsArray())
            {
                JsonObject node = affected!.AsObject().Single().Value!.AsObject();
                JsonObject fields = new JsonObject();
                foreach (string part in new[] { "FinalFields", "NewFields" })
                {
                    foreach (KeyValuePair<string, JsonNode?> field in node[part] as JsonObject ?? new JsonObject())
                        fields[field.Key] = field.Value?.DeepClone();
                }
                yield return new Entry(
                    node["LedgerEntryType"]!.GetValue<string>(), node["LedgerIndex"]!.GetValue<string>(), fields, transaction);
            }
        }

        private static string Sha512Half(params byte[][] parts)
            => Convert.ToHexString(SHA512.HashData(parts.SelectMany(part => part).ToArray()), 0, 32);

        private static IEnumerable<JsonNode> Read(string name)
            => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", name)))!
                .AsArray()
                .Select(line => line!);
    }
}
