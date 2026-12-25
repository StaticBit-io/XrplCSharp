using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.BinaryCodec.Types;

using PaymentPath = Xrpl.BinaryCodec.Types.Path;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>The public codec of one network, and that two of them do not see each other.</summary>
    [TestClass]
    public class TestUProtocolCodec
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Destination = "r9LqNeG6qHxjeUocjvVki2XR35weJ9mZgQ";
        private const string Signer = "rJZdUusLDtY9NEsGea7ijqhVrXv98rYBYN";
        private const string Channel = "43904CBFCDCEC530B4037871F86EE90BF799DF8D2E0EA564BC8A3F332E4F5FB1";
        private const string XrpIso = "0000000000000000000000005852500000000000";
        private const string XahIso = "0000000000000000000000005841480000000000";

        private static readonly ProtocolCodec Xahau = new ProtocolCodec(ProtocolDefinitions.Parse(
            ReadFixture("XahauDefinitions.json"),
            new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false)));

        private static readonly ProtocolCodec Xrpl = new ProtocolCodec(ProtocolDefinitions.Xrpl);

        private static string ReadFixture(string name)
            => File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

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

        /// <summary>
        /// Shows only that one calls the other. That neither changed is shown by the fixed values below.
        /// </summary>
        [TestMethod]
        public void TestUStaticCodec_DelegatesToTheXrplInstance()
        {
            JsonObject payment = Payment("XRP", "XAH");
            string blob = XrplBinaryCodec.Encode(payment);

            Assert.AreEqual(blob, Xrpl.Encode(payment));
            Assert.AreEqual(XrplBinaryCodec.EncodeForSigning(payment), Xrpl.EncodeForSigning(payment));
            Assert.AreEqual(XrplBinaryCodec.EncodeForMultiSigning(payment, Signer), Xrpl.EncodeForMultiSigning(payment, Signer));
            Assert.AreEqual(XrplBinaryCodec.Decode(blob).ToJsonString(), Xrpl.Decode(blob).ToJsonString());
        }

        /// <summary>The values are what commit 33405a1d gave, before the static codec called this one.</summary>
        [TestMethod]
        public void TestUStaticCodec_KeepsItsOutput()
        {
            const string BeforeSignature = "120000220000000024000000076140000000000F424068400000000000000C69D485543DF729C00000000000000000000000000058414800000000005B812C9D57731E27A2DA8B1830195F88EF32A3B67300";
            const string AfterSignature = "8114B5F762798A53D543A014CAF8B297CFF8F2F937E883145B812C9D57731E27A2DA8B1830195F88EF32A3B6F9EA7D01ABE1F101121000000000000000000000000000000000000000003000000000000000000000000058414800000000005B812C9D57731E27A2DA8B1830195F88EF32A3B600";
            JsonObject payment = Payment("XRP", "XAH");
            string blob = BeforeSignature + "7402ABCD" + AfterSignature;

            Assert.AreEqual(blob, XrplBinaryCodec.Encode(payment));
            Assert.AreEqual("53545800" + BeforeSignature + AfterSignature, XrplBinaryCodec.EncodeForSigning(payment));
            Assert.AreEqual(
                "534D5400" + BeforeSignature + AfterSignature + "C0A5ABEF242802EFED4B041E8F2D4A8CC86AE3D1",
                XrplBinaryCodec.EncodeForMultiSigning(payment, Signer));
            Assert.AreEqual(
                "{\"TransactionType\":\"Payment\",\"Flags\":0,\"Sequence\":7,\"Amount\":\"1000000\",\"Fee\":\"12\",\"SendMax\":{\"value\":\"1.5\",\"currency\":\"XAH\",\"issuer\":\"r9LqNeG6qHxjeUocjvVki2XR35weJ9mZgQ\"},\"SigningPubKey\":\"\",\"TxnSignature\":\"ABCD\",\"Account\":\"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh\",\"Destination\":\"r9LqNeG6qHxjeUocjvVki2XR35weJ9mZgQ\",\"Memos\":[{\"Memo\":{\"MemoData\":\"AB\"}}],\"Paths\":[[{\"type\":16,\"currency\":\"XRP\"},{\"type\":48,\"currency\":\"XAH\",\"issuer\":\"r9LqNeG6qHxjeUocjvVki2XR35weJ9mZgQ\"}]]}",
                XrplBinaryCodec.Decode(blob).ToJsonString());
            Assert.AreEqual(
                "434C4D00" + Channel + "00000000000003E8",
                XrplBinaryCodec.EncodeForSigningClaim(new JsonObject { ["channel"] = Channel, ["amount"] = "1000" }));
        }

        /// <summary>The types and their order are those of commit 33405a1d too.</summary>
        [TestMethod]
        public void TestUStaticCodec_KeepsItsExceptions()
        {
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.Decode(null));
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.Encode((JsonNode)null));
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.EncodeForSigning(null));
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.EncodeForMultiSigning(null, Signer));
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.EncodeForMultiSigning(Payment("XRP", "XAH"), null));
            Assert.ThrowsExactly<NullReferenceException>(() => XrplBinaryCodec.SerializeJson(null));

            Assert.AreEqual("The hex string is invalid because it has an odd length", ClaimError<FormatException>("\"ABC\"", "\"-1\""));
            Assert.AreEqual("buffer should be 32 bytes (Parameter 'buffer')", ClaimError<ArgumentException>("\"AB\"", "\"-1\""));
            Assert.AreEqual("Could not find any recognizable digits.", ClaimError<FormatException>("\"ZZ\"", "\"1.5\""));
            ClaimError<InvalidOperationException>("5", "\"-1\"");
            Assert.AreEqual("Missing 'channel' property", ClaimError<ArgumentException>("null", "null"));
            Assert.AreEqual("Missing 'amount' property", ClaimError<ArgumentException>("\"ABC\"", "null"));
            Assert.AreEqual(
                "'amount' must be a non-negative integer number of drops, as a string or a number: \"-1\"",
                ClaimError<ArgumentException>("\"" + Channel + "\"", "\"-1\""));

            // An empty path is reported before a missing step of a later one.
            var obj = new StObject();
            obj[Field.Paths] = new PathSet(new[] { new PaymentPath(), new PaymentPath { null } });
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(() => obj.ToBytes());
            Assert.AreEqual("Empty path in pathset", error.Message);

            static string ClaimError<T>(string channel, string amount) where T : Exception
                => Assert.ThrowsExactly<T>(() => XrplBinaryCodec.EncodeForSigningClaim(
                    JsonNode.Parse("{\"channel\":" + channel + ",\"amount\":" + amount + "}"))).Message;
        }

        /// <summary>
        /// The table is public and shared by the process, so this test must not run beside others.
        /// </summary>
        [TestMethod]
        [DoNotParallelize]
        public void TestUPublicHexTable_DoesNotReachSignedBytes()
        {
            JsonObject payment = Payment("XAH", "XRP");
            string blob = Xahau.Encode(payment);
            string signing = Xahau.EncodeForSigning(payment);
            string decoded = Xahau.Decode(blob).ToJsonString();
            string[] table = (string[])BytesList.HexLookup.Clone();
            try
            {
                Array.Fill(BytesList.HexLookup, "00");
                Assert.AreEqual(blob, Xahau.Encode(payment));
                Assert.AreEqual(signing, Xahau.EncodeForSigning(payment));
                Assert.AreEqual(decoded, Xahau.Decode(blob).ToJsonString());

                const string Claim = "434C4D00" + Channel + "00000000000003E8";
                Assert.AreEqual(Claim, Xahau.EncodeForSigningClaim(Channel, 1000));
                Assert.AreEqual(Claim, Xrpl.EncodeForSigningClaim(Channel, 1000));
                Assert.AreEqual(
                    Claim,
                    XrplBinaryCodec.EncodeForSigningClaim(new JsonObject { ["channel"] = Channel, ["amount"] = "1000" }));

                // The other output of the XRP Ledger's side has always gone through the table.
                Assert.AreEqual("000000", XrplBinaryCodec.Encode(new JsonObject { ["MemoData"] = "43" }));
            }
            finally
            {
                table.CopyTo(BytesList.HexLookup, 0);
            }
        }

        /// <summary>The exceptions that the documentation of the codec names.</summary>
        [TestMethod]
        public void TestUDocumentedExceptions_OfEncoding()
        {
            foreach (Func<JsonNode, string> encode in new Func<JsonNode, string>[]
            {
                Xahau.Encode, Xahau.EncodeForSigning, json => Xahau.EncodeForMultiSigning(json, Signer),
            })
            {
                Refused<InvalidJsonException>("[]");
                Refused<InvalidJsonException>("{\"Account\":\"nonsense\"}");
                Refused<InvalidJsonException>("{\"Amount\":\"abc\"}");
                Refused<KeyNotFoundException>("{\"TransactionType\":\"NoSuch\"}");
                Refused<ArgumentException>("{\"AccountTxnID\":\"AB\"}");
                Refused<InvalidAmountValueException>(
                    "{\"Amount\":{\"value\":\"abc\",\"currency\":\"USD\",\"issuer\":\"" + Account + "\"}}");
                Refused<BinaryCodecException>("{\"Amount\":\"1.5\"}");
                Refused<BinaryCodecException>("{\"Paths\":[[{\"issuer\":\"\"}]]}");
                Refused<NullReferenceException>("{\"Account\":null}");

                void Refused<T>(string json) where T : Exception
                    => Assert.ThrowsExactly<T>(() => encode(JsonNode.Parse(json)), json);
            }

            Assert.ThrowsExactly<EncodingFormatException>(() => Xahau.EncodeForMultiSigning(Payment("XAH", "XRP"), "nonsense"));
            Assert.ThrowsExactly<EncodingFormatException>(() => Xahau.EncodeForMultiSigning(Payment("XAH", "XRP"), ""));
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.EncodeForMultiSigning(Payment("XAH", "XRP"), null));
            Assert.ThrowsExactly<FormatException>(() => Xahau.EncodeForSigningClaim("ABC", 1));
            Assert.ThrowsExactly<ArgumentNullException>(() => Xahau.EncodeForSigningClaim(null, 1));
        }

        [TestMethod]
        public void TestUDocumentedExceptions_OfDecoding()
        {
            Assert.ThrowsExactly<FormatException>(() => Xahau.Decode("ABC"));
            Assert.ThrowsExactly<FormatException>(() => Xahau.Decode("ZZ"));
            Assert.ThrowsExactly<FormatException>(() => Xahau.Decode("8105AABBCCDDEE"));
            Assert.ThrowsExactly<ArgumentException>(() => Xahau.Decode("2200"));
            Assert.ThrowsExactly<InvalidOperationException>(() => Xahau.Decode("61"));
            Assert.ThrowsExactly<InvalidOperationException>(() => Xahau.Decode("81FF"));
            Assert.ThrowsExactly<KeyNotFoundException>(() => Xahau.Decode("12FFFE"));
            Assert.ThrowsExactly<KeyNotFoundException>(() => Xahau.Decode("10EE01"));
            Assert.ThrowsExactly<BinaryCodecException>(() => Xahau.Decode(string.Concat(Enumerable.Repeat("EA", 40))));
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
            foreach ((Action<JsonObject> add, string path) in new (Action<JsonObject>, string)[]
            {
                (json => json["Memos"]![0]!["Memo"]!["MemoDtaa"] = "CD", "Memos[0].Memo.MemoDtaa"),
                (json => json["ledger_index"] = 5, "ledger_index"),
            })
            {
                JsonObject changed = payment.DeepClone().AsObject();
                add(changed);
                Assert.AreEqual(expected, Xahau.Encode(changed), path);
                InvalidJsonException error = Assert.ThrowsExactly<InvalidJsonException>(() => Xahau.EncodeForSigning(changed));
                Assert.AreEqual("unknown field " + path, error.Message);
                error = Assert.ThrowsExactly<InvalidJsonException>(() => Xahau.EncodeForMultiSigning(changed, Signer));
                Assert.AreEqual("unknown field " + path, error.Message);
            }

            // "hash" is a known name that is never written, so it is no error for signing either.
            string signing = Xahau.EncodeForSigning(payment);
            payment["hash"] = new string('0', 64);
            Assert.AreEqual(expected, Xahau.Encode(payment));
            Assert.AreEqual(signing, Xahau.EncodeForSigning(payment));
        }

        [TestMethod]
        public void TestUClaim_HasOneLayoutForNativeAmounts()
        {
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
                new[]
                {
                    "get_Definitions", "Decode", "Encode", "EncodeForSigning", "EncodeForMultiSigning",
                    // One for the native currency and one for a token.
                    "EncodeForSigningClaim", "EncodeForSigningClaim",
                },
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
