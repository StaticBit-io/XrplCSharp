using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Hashing;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>The public codec of one network, and that two of them do not see each other.</summary>
    [TestClass]
    public class TestUProtocolCodec
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Destination = "r9LqNeG6qHxjeUocjvVki2XR35weJ9mZgQ";
        private const string Signer = "rJZdUusLDtY9NEsGea7ijqhVrXv98rYBYN";
        private const string XrpIso = "0000000000000000000000005852500000000000";
        private const string XahIso = "0000000000000000000000005841480000000000";

        private static readonly ProtocolCodec Xahau = new ProtocolCodec(ProtocolDefinitions.Parse(
            ReadFixture("XahauDefinitions.json"),
            new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false)));

        private static readonly ProtocolCodec Xrpl = new ProtocolCodec(ProtocolDefinitions.Xrpl);

        private static string ReadFixture(string name)
            => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

        private static string Text(JsonNode node, string member) => node[member]!.GetValue<string>();

        /// <summary>A payment whose path goes through the native currency and whose token has the other network's native code.</summary>
        private static JsonObject Payment(string native, string token) => new JsonObject
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Account,
            ["Destination"] = Destination,
            ["Amount"] = "1000000",
            ["SendMax"] = new JsonObject { ["value"] = "1.5", ["currency"] = token, ["issuer"] = Destination },
            ["Paths"] = new JsonArray(new JsonArray(
                new JsonObject { ["currency"] = native },
                new JsonObject { ["currency"] = token, ["issuer"] = Destination })),
            ["Memos"] = new JsonArray(new JsonObject { ["Memo"] = new JsonObject { ["MemoData"] = "AB" } }),
            ["Fee"] = "12",
            ["Flags"] = 0,
            ["Sequence"] = 7,
            ["SigningPubKey"] = "",
            ["TxnSignature"] = "ABCD",
        };

        [TestMethod]
        public void TestUDefinitions_AreTheOnesGiven()
        {
            Assert.AreSame(ProtocolDefinitions.Xrpl, Xrpl.Definitions);
            Assert.AreEqual("XAH", Xahau.Definitions.NativeCurrencyCode);
            Assert.ThrowsExactly<ArgumentNullException>(() => new ProtocolCodec(null));
        }

        [TestMethod]
        public void TestURealXahauTransactions_BothWaysAndHash()
        {
            foreach (JsonNode transaction in JsonNode.Parse(ReadFixture("XahauTransactions.json"))!["transactions"]!.AsArray())
            {
                string blob = Text(transaction, "blob");
                string hash = Text(transaction, "hash");
                JsonNode json = Xahau.Decode(blob);
                Assert.AreEqual(Text(transaction, "type"), Text(json, "TransactionType"), hash);

                string encoded = Xahau.Encode(JsonNode.Parse(json.ToJsonString()));
                Assert.AreEqual(blob, encoded, hash);
                var hasher = new Sha512((uint)HashPrefix.TransactionId);
                hasher.Put(Convert.FromHexString(encoded));
                Assert.AreEqual(hash, Convert.ToHexString(hasher.Finish256()));

                string meta = Text(transaction, "meta");
                Assert.AreEqual(meta, Xahau.Encode(JsonNode.Parse(Xahau.Decode(meta).ToJsonString())), hash);
            }
        }

        [TestMethod]
        public void TestUXrplInstance_IsTheStaticCodec()
        {
            JsonObject payment = Payment("XRP", "XAH");
            string blob = XrplBinaryCodec.Encode(payment);

            Assert.AreEqual(blob, Xrpl.Encode(payment));
            Assert.AreEqual(XrplBinaryCodec.EncodeForSigning(payment), Xrpl.EncodeForSigning(payment));
            Assert.AreEqual(XrplBinaryCodec.EncodeForMultiSigning(payment, Signer), Xrpl.EncodeForMultiSigning(payment, Signer));
            Assert.AreEqual(XrplBinaryCodec.Decode(blob).ToJsonString(), Xrpl.Decode(blob).ToJsonString());
        }

        [TestMethod]
        public void TestUNativeAndIssued_AreTheOnesOfTheNetwork()
        {
            JsonObject onXahau = Payment("XAH", "XRP");
            JsonObject onXrpl = Payment("XRP", "XAH");
            string xahau = Xahau.Encode(onXahau);
            string xrpl = Xrpl.Encode(onXrpl);

            // The two differ in the code of the token and in nothing else.
            StringAssert.Contains(xahau, XrpIso);
            Assert.AreEqual(xrpl, xahau.Replace(XrpIso, XahIso));

            foreach ((ProtocolCodec codec, string blob, JsonObject json) in new[] { (Xahau, xahau, onXahau), (Xrpl, xrpl, onXrpl) })
            {
                JsonNode decoded = codec.Decode(blob);
                Assert.AreEqual(json["SendMax"]!.ToJsonString(), decoded["SendMax"]!.ToJsonString());
                Assert.AreEqual(Text(json["Paths"]![0]![0], "currency"), Text(decoded["Paths"]![0]![0], "currency"));
                Assert.AreEqual(Text(json["Paths"]![0]![1], "currency"), Text(decoded["Paths"]![0]![1], "currency"));
            }

            // Read with the other codec, the token has the native code of that network and stays apart from it.
            JsonNode foreign = Xrpl.Decode(xahau);
            Assert.AreEqual(XrpIso, Text(foreign["SendMax"], "currency"));
            Assert.AreEqual(xahau, Xrpl.Encode(JsonNode.Parse(foreign.ToJsonString())));
        }

        [TestMethod]
        public void TestUSigning_TakesTheSigningFieldsAndThePrefix()
        {
            JsonObject payment = Payment("XAH", "XRP");
            JsonObject unsigned = payment.DeepClone().AsObject();
            unsigned.Remove("TxnSignature");
            string fields = Xahau.Encode(unsigned);

            Assert.AreEqual("53545800" + fields, Xahau.EncodeForSigning(payment));
            string signer = Xahau.Encode(new JsonObject { ["Account"] = Signer }).Substring(4);
            Assert.AreEqual("534D5400" + fields + signer, Xahau.EncodeForMultiSigning(payment, Signer));
            Assert.IsTrue(payment.ContainsKey("TxnSignature"), "the caller's object is not changed");
        }

        [TestMethod]
        public void TestUUnknownMember_IsRefusedOnlyForSigning()
        {
            JsonObject payment = Payment("XAH", "XRP");
            string expected = Xahau.Encode(payment);
            payment["Memos"]![0]!["Memo"]!["MemoDtaa"] = "CD";
            payment["hash"] = new string('0', 64);
            payment["ledger_index"] = 5;

            // "hash" is a known name that is never written.
            Assert.AreEqual(expected, Xahau.Encode(payment));
            Assert.ThrowsExactly<InvalidJsonException>(() => Xahau.EncodeForSigning(payment));
            payment.Remove("ledger_index");
            InvalidJsonException error = Assert.ThrowsExactly<InvalidJsonException>(() => Xahau.EncodeForSigning(payment));
            Assert.AreEqual("unknown field Memos[0].Memo.MemoDtaa", error.Message);
            Assert.ThrowsExactly<InvalidJsonException>(() => Xahau.EncodeForMultiSigning(payment, Signer));
        }

        [TestMethod]
        public void TestUClaim_HasOneLayoutForNativeAmounts()
        {
            const string Channel = "43904CBFCDCEC530B4037871F86EE90BF799DF8D2E0EA564BC8A3F332E4F5FB1";
            foreach (ProtocolCodec codec in new[] { Xahau, Xrpl })
            {
                Assert.AreEqual("434C4D00" + Channel + "00000000000003E8", codec.EncodeForSigningClaim(Channel, 1000));
                Assert.AreEqual("434C4D00" + Channel + "FFFFFFFFFFFFFFFF", codec.EncodeForSigningClaim(Channel, ulong.MaxValue));
                Assert.ThrowsExactly<ArgumentException>(() => codec.EncodeForSigningClaim("AB", 1));
            }

            Assert.AreEqual(
                Xrpl.EncodeForSigningClaim(Channel, 1000),
                XrplBinaryCodec.EncodeForSigningClaim(new JsonObject { ["channel"] = Channel, ["amount"] = "1000" }));
        }

        [TestMethod]
        public void TestUNull_IsRefused()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.Decode(null));
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.Encode(null));
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.EncodeForSigning(null));
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.EncodeForMultiSigning(null, Signer));
        }

        /// <summary>
        /// Values of this library hold arrays that a caller can change and that the codec may share, so none is handed out.
        /// </summary>
        [TestMethod]
        public void TestUPublicMembers_TakeAndGiveOnlyJsonAndText()
        {
            Type[] allowed = { typeof(string), typeof(ulong), typeof(JsonNode), typeof(ProtocolDefinitions) };
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            Assert.IsEmpty(typeof(ProtocolCodec).GetFields(Declared));
            MethodInfo[] methods = typeof(ProtocolCodec).GetMethods(Declared);
            CollectionAssert.AreEquivalent(
                new[] { "get_Definitions", "Decode", "Encode", "EncodeForSigning", "EncodeForMultiSigning", "EncodeForSigningClaim" },
                methods.Select(method => method.Name).ToArray());
            foreach (MethodInfo method in methods)
            {
                Assert.Contains(method.ReturnType, allowed, method.Name);
                foreach (ParameterInfo parameter in method.GetParameters())
                    Assert.Contains(parameter.ParameterType, allowed, method.Name);
            }
        }

        [TestMethod]
        public void TestUTwoCodecsInParallel()
        {
            const int Threads = 8;
            const int Rounds = 10_000;
            string xahauText = Payment("XAH", "XRP").ToJsonString();
            string xrplText = Payment("XRP", "XAH").ToJsonString();
            string xahauAlone = Xahau.EncodeForSigning(JsonNode.Parse(xahauText));
            string xrplAlone = Xrpl.EncodeForSigning(JsonNode.Parse(xrplText));
            Assert.AreNotEqual(xahauAlone, xrplAlone);

            var failures = new List<string>();
            using var start = new Barrier(Threads);
            Thread[] threads = Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
            {
                try
                {
                    // Each thread has JSON of its own: a JsonNode builds its members when they are first read.
                    JsonNode xahau = JsonNode.Parse(xahauText);
                    JsonNode xrpl = JsonNode.Parse(xrplText);
                    start.SignalAndWait();
                    for (int round = 0; round < Rounds; round++)
                    {
                        if (Xahau.EncodeForSigning(xahau) != xahauAlone || Xrpl.EncodeForSigning(xrpl) != xrplAlone)
                            throw new InvalidOperationException($"other bytes in round {round}");
                    }
                }
                catch (Exception e)
                {
                    lock (failures)
                        failures.Add(e.ToString());
                }
            })).ToArray();

            foreach (Thread thread in threads)
                thread.Start();
            foreach (Thread thread in threads)
                thread.Join();
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }
    }
}
