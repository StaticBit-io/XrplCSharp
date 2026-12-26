using System;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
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
    /// <summary>The one transaction that a manifest gives, what is refused before it leaves, and what the wait says.</summary>
    [TestClass]
    public class TestUSetManifest
    {
        private const ulong BaseFee = 10;

        // Mainnet, ledger 27182656, transaction 1856BF3D...: a manifest with a domain, an Ed25519 master key and a secp256k1
        // signing key.
        private const string MainnetBlob =
            "12005B21000053592400000000684000000000005CF8730074008114088F66E242CAE068CFC03EDC7A6EBC0473C6E37AE05A2400000001"
            + "7121ED2DA9036CA9B965AB6C471CA3533E05237C65B063BFF37744FEDAACD94870D32573210348B7D16843522C7E270969F3936CC20D4D"
            + "6ABF13DC2957502D56CF6E74C40B5D764730450221008FFCC847216F943EE25FED51B01A9D93156675C45C5092DFF357CE59E8F433FF02"
            + "203DE641564DD76286F68F3E1B1D3EF39A890B2C4025387CF7B9D1ED3703052552770B7872706C77696E2E636F6D701240FDDCCEF8943A"
            + "5B79526D153776751AD129AB88E8022D1ADC19FAB0BEE6704D9CFEC15439C1C61817E66DA6E6EA1168EEB8F82A1FC9F2AB45B4212C8651"
            + "FE2B0BE1";

        private static readonly LedgerKey Master = LedgerKey.FromEntropy(Enumerable.Repeat((byte)3, 16).ToArray(), "ed25519");
        private static readonly LedgerKey Signing = LedgerKey.FromEntropy(Enumerable.Repeat((byte)4, 16).ToArray(), "secp256k1");

        [TestMethod]
        public void TestUBuild_GivesTheBytesThatTheNetworkTook()
        {
            NetworkVector[] vectors = NetworkVectors.Transactions.Where(v => v.Type == "SetManifest").ToArray();
            Assert.AreEqual(4, vectors.Length);
            foreach (NetworkVector vector in vectors)
            {
                JsonObject manifest = JsonNode.Parse(vector.Json)!["Manifest"]!.AsObject();

                XahauSignature built = ManifestRelay.Build(TestManifests.Text(manifest), XahauNetwork.Testnet, BaseFee);

                Assert.AreEqual(vector.Blob, built.Blob, vector.ToString());
                Assert.AreEqual(vector.Hash, built.Hash, vector.ToString());
            }
        }

        [TestMethod]
        public void TestUBuild_GivesTheBytesOfMainnetWithADomain()
        {
            JsonObject manifest = XahauBinary.Decode(MainnetBlob, out _)!["Manifest"]!.AsObject();
            string text = TestManifests.Text(manifest);
            // As it stands in a file, over several lines.
            string wrapped = "  " + text[..72] + "\r\n" + text[72..144] + "\n\t" + text[144..] + " \n";

            XahauSignature built = ManifestRelay.Build(wrapped, XahauNetwork.Mainnet, BaseFee);

            Assert.AreEqual(MainnetBlob, built.Blob);
            Assert.AreEqual("1856BF3D030385C9C97AF0BB0B19B74737D1C55BE9D913AF52FEE83BFB2CDFE4", built.Hash);
        }

        [TestMethod]
        [DataRow(10UL)]
        [DataRow(25UL)]
        public void TestUFee_IsCountedFromTheBytesOfTheManifest(ulong baseFee)
        {
            // In another order than the canonical one, which the node writes again.
            JsonObject manifest = TestManifests.Sign(TestManifests.Fields(Master, Signing, 1), Master, Signing);
            int bytes = XahauBinary.Encode(manifest).Length / 2;
            string canonical = XahauBinary.Encode(manifest);
            const string sequence = "2400000001";
            StringAssert.StartsWith(canonical, sequence);
            string moved = Convert.ToBase64String(Convert.FromHexString(canonical[sequence.Length..] + sequence));

            string blob = ManifestRelay.Build(moved, XahauNetwork.Mainnet, baseFee).Blob;

            Assert.AreEqual(ManifestRelay.Build(TestManifests.Text(manifest), XahauNetwork.Mainnet, baseFee).Blob, blob);
            JsonObject sent = XahauBinary.Decode(blob, out _)!;
            Assert.AreEqual((baseFee * (ulong)(100 + 10 * bytes)).ToString(), sent["Fee"]!.GetValue<string>());
            Assert.AreEqual(Master.DerivedAddress, sent["Account"]!.GetValue<string>());
        }

        [TestMethod]
        [DataRow(0UL)]
        [DataRow(ulong.MaxValue)]
        [DataRow(100_000_000_000_000UL)]
        public void TestUFee_ThatThereIsNoneFor_IsRefused(ulong baseFee)
        {
            string manifest = TestManifests.Make(Master, Signing);

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => ManifestRelay.Build(manifest, XahauNetwork.Mainnet, baseFee));
        }

        [TestMethod]
        [DataRow("ed25519", "secp256k1")]
        [DataRow("ed25519", "ed25519")]
        [DataRow("secp256k1", "ed25519")]
        [DataRow("secp256k1", "secp256k1")]
        public void TestUBothKindsOfKeys_SignAManifest(string master, string signing)
        {
            using LedgerKey one = TestManifests.Key(master);
            using LedgerKey other = TestManifests.Key(signing);

            ManifestRelay.Build(TestManifests.Make(one, other, 7, "a-b.example.com"), XahauNetwork.Mainnet, BaseFee);
            ManifestRelay.Build(TestManifests.Make(one, null, uint.MaxValue), XahauNetwork.Mainnet, BaseFee);
        }

        [TestMethod]
        [DataRow("", "Manifest")]
        [DataRow("no base64 !", "Manifest")]
        [DataRow("AAAA", "Manifest")]
        [DataRow("JAAAAA", "Manifest")]
        [DataRow("JAAAAAF_", "Manifest")]
        public void TestUText_ThatIsNoManifest_IsRefused(string text, string path)
            => AssertRefused(text, path);

        [TestMethod]
        public void TestUText_ThatIsCutLongerOrWithoutItsPadding_IsRefused()
        {
            string good = TestManifests.Make(Master, Signing);
            byte[] bytes = Convert.FromBase64String(good);

            AssertRefused(new string('A', 5000), "Manifest");
            AssertRefused(Convert.ToBase64String(bytes[..^1]), "Manifest");
            AssertRefused(Convert.ToBase64String([.. bytes, 0xE1]), "Manifest");
            // A field twice.
            AssertRefused(Convert.ToBase64String([.. bytes[..5], .. bytes]), "Manifest");
            string padded = Convert.ToBase64String([0x24, 0, 0, 0, 1]);
            AssertRefused(padded.TrimEnd('='), "Manifest");
        }

        [TestMethod]
        public void TestUValidatorToken_IsRefusedWithoutItsSecretInTheMessage()
        {
            const string secret = "9ED45F866241CC18A2747B54387C0625907972F4CE66D6DE6CA6E9FA2F4D6FD1";
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $$"""{"manifest":"{{TestManifests.Make(Master, Signing)}}","validation_secret_key":"{{secret}}"}"""));

            XahauTransactionException refused = AssertRefused(token, "Manifest");

            StringAssert.Contains(refused.Message, "secret");
            Assert.IsFalse(refused.ToString().Contains(secret, StringComparison.Ordinal));
        }

        [TestMethod]
        [DataRow("\"Version\":0", "Manifest.Version")]
        [DataRow("\"Version\":1", "Manifest.Version")]
        [DataRow("\"Account\":\"" + WalletTransactions.Two + "\"", "Manifest.Account")]
        [DataRow("\"Sequence\":null", "Manifest.Sequence")]
        [DataRow("\"PublicKey\":null", "Manifest.PublicKey")]
        [DataRow("\"SigningPubKey\":null", "Manifest.SigningPubKey")]
        [DataRow("\"Signature\":null", "Manifest.Signature")]
        [DataRow("\"MasterSignature\":null", "Manifest.MasterSignature")]
        [DataRow("\"PublicKey\":\"05\"", "Manifest.PublicKey")]
        [DataRow("\"SigningPubKey\":\"\"", "Manifest.SigningPubKey")]
        // The number of a revocation, which has no signing key.
        [DataRow("\"Sequence\":4294967295", "Manifest.SigningPubKey")]
        // A field that the signatures cover was changed after them.
        [DataRow("\"Sequence\":2", "Manifest.Signature")]
        [DataRow("\"Signature\":\"3000\"", "Manifest.Signature")]
        [DataRow("\"MasterSignature\":\"00\"", "Manifest.MasterSignature")]
        public void TestUManifest_ThatTheNodeRefuses_IsNotBuilt(string change, string path)
        {
            JsonObject manifest = TestManifests.Sign(TestManifests.Fields(Master, Signing, 1), Master, Signing);

            AssertRefused(TestManifests.Text(WalletTransactions.Change(manifest, change)), path);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("abc")]
        [DataRow("localhost")]
        [DataRow("-a.com")]
        [DataRow("a-.com")]
        [DataRow("a.c")]
        [DataRow("a.b1")]
        [DataRow("a b.com")]
        [DataRow("a.com\n")]
        [DataRow("exämple.com")]
        [DataRow("a123456789012345678901234567890123456789012345678901234567890123.com")]
        [DataRow("abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcdefghij.abcd.com")]
        public void TestUDomain_ThatTheNodeRefuses_IsNotBuilt(string domain)
            => AssertRefused(TestManifests.Make(Master, Signing, 1, domain), "Manifest.Domain");

        [TestMethod]
        public void TestURules_OfKeysAndRevocations()
        {
            AssertRefused(TestManifests.Make(Master, Master), "Manifest.SigningPubKey");

            JsonObject revocation = TestManifests.Sign(TestManifests.Fields(Master, null, uint.MaxValue), Master, null);
            revocation["Signature"] = "3000";
            AssertRefused(TestManifests.Text(revocation), "Manifest.Signature");

            AssertRefused(TestManifests.Make(Master, null), "Manifest.SigningPubKey");
        }

        /// <summary>Both verify as mathematics, and the node takes only one of the two (<c>PublicKey.cpp:113</c>, <c>:155</c>).</summary>
        [TestMethod]
        public void TestUSignature_ThatIsNotCanonical_IsNotBuilt()
        {
            JsonObject manifest = TestManifests.Sign(TestManifests.Fields(Master, Signing, 1), Master, Signing);

            JsonObject highS = manifest.DeepClone().AsObject();
            highS["Signature"] = Convert.ToHexString(WithHighS(Convert.FromHexString(manifest["Signature"]!.GetValue<string>())));
            StringAssert.Contains(AssertRefused(TestManifests.Text(highS), "Manifest.Signature").Message, "canonical");

            byte[] signature = Convert.FromHexString(manifest["MasterSignature"]!.GetValue<string>());
            BigInteger order = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493");
            BigInteger s = new BigInteger(signature.AsSpan(32), isUnsigned: true) + order;
            byte[] bytes = s.ToByteArray(isUnsigned: true);
            Array.Clear(signature, 32, 32);
            bytes.CopyTo(signature, 32);
            JsonObject large = manifest.DeepClone().AsObject();
            large["MasterSignature"] = Convert.ToHexString(signature);
            AssertRefused(TestManifests.Text(large), "Manifest.MasterSignature");
        }

        [TestMethod]
        public async Task TestUBlobWithAWrongSignature_IsNotSent()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject transaction = XahauBinary.Decode(Built(), out _)!;
            transaction["Manifest"]!["Sequence"] = 2;
            string changed = XahauBinary.Encode(transaction);

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => node.Client.Submit(changed, XahauSubmitOptions.WithoutRecord));

            Assert.AreEqual(XahauRefusalReason.Signature, refused.Reason);
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_ReturnsWhenItIsInAValidatedLedger()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;

            XahauTransactionOutcome outcome = await RelayAsync(node);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            Assert.AreEqual(ManifestRelay.Build(Text(), XahauNetwork.Mainnet, BaseFee).Hash, outcome.Transaction.Hash);
            Assert.AreEqual(LedgerNode.Before + 2, outcome.Transaction.LedgerIndex);
            Assert.AreEqual(Built(), node.Sent("submit")["tx_blob"]!.GetValue<string>());
        }

        /// <summary>The preliminary answer of a node proves nothing: what was refused can be in a ledger.</summary>
        [TestMethod]
        [DataRow("tefALREADY")]
        [DataRow("tefPAST_MANIFEST_SEQ")]
        [DataRow("terNO_ACCOUNT")]
        [DataRow("temMALFORMED")]
        public async Task TestUSubmitAndWait_ReturnsForARefusedOneThatIsInALedger(string answer)
        {
            await using LedgerNode node = await Node(answer).ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 3;

            XahauTransactionOutcome outcome = await RelayAsync(node);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            Assert.AreEqual(1, node.Count("submit"));
        }

        [TestMethod]
        [DataRow("terNO_ACCOUNT", "master key")]
        [DataRow("terINSUF_FEE_B", "master key")]
        [DataRow("tefPAST_MANIFEST_SEQ", "higher number")]
        [DataRow("tefREVOKED_MANIFEST", "revocation")]
        [DataRow("tefMANIFEST_KEY_IN_USE", "clash of the master key")]
        [DataRow("telINSUF_FEE_P", "hooks")]
        [DataRow("temMALFORMED", "not final")]
        [DataRow("tesSUCCESS", "")]
        public async Task TestUSubmitAndWait_EndsAsUnknownWhenTheTimeIsOver(string answer, string says)
        {
            await using LedgerNode node = await Node(answer).ConnectAsync();

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => RelayAsync(node, TimeSpan.FromMilliseconds(500)));

            Assert.AreEqual(answer, unknown.PreliminaryResult);
            StringAssert.Contains(unknown.Message, says);
            Assert.IsFalse(unknown.Message.Contains("Sequence 0", StringComparison.Ordinal), unknown.Message);
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_WaitsOnWhenTheAnswerIsLost()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;
            node.OnSubmit = (session, request) => session.FailAsync(request, "tooBusy");

            XahauTransactionOutcome outcome = await RelayAsync(node);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_OfAClaimedFeeIsAFailure()
        {
            await using LedgerNode node = await Node("tecDIR_FULL").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;
            node.FinalResult = "tecDIR_FULL";
            Func<NodeSession, NodeRequest, Task<bool>> fee = node.Intercept!;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "tx")
                    return await fee(session, request);
                string hash = JsonNode.Parse(request.Text)!["transaction"]!.GetValue<string>();
                await session.AnswerAsync(request, $$$"""
                    {"tx_json":{"TransactionType":"SetManifest","Fee":"2650","Sequence":0},"hash":"{{{hash}}}",
                     "ledger_index":{{{LedgerNode.Before + 2}}},"meta":{"TransactionResult":"tecDIR_FULL",{{{LedgerNode.Metadata}}}},
                     "validated":true}
                    """);
                return true;
            };

            XahauTransactionFailedException failed =
                await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => RelayAsync(node));

            Assert.AreEqual("tecDIR_FULL", failed.EngineResult);
            StringAssert.Contains(failed.Message, "fee of");
            Assert.IsFalse(failed.Message.Contains("is used up", StringComparison.Ordinal), failed.Message);
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_SubmitsNothingForAFeeAboveTheLimit()
        {
            await using LedgerNode node = await Node("tesSUCCESS", baseFee: "1000").ConnectAsync();

            await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(() => RelayAsync(node));

            Assert.AreEqual(0, node.Count("submit"));
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_SubmitsNothingWithoutTheBaseFee()
        {
            await using LedgerNode node = await Node("tesSUCCESS", baseFee: null).ConnectAsync();

            await Assert.ThrowsExactlyAsync<UnreadableResultException>(() => RelayAsync(node));

            Assert.AreEqual(0, node.Count("submit"));
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_AsksNothingForAWrongManifest()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => ManifestRelay.SubmitAndWait(node.Client, "AAAA", XahauSubmitOptions.WithoutRecord, Observed<int>.Limit, default));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
                () => ManifestRelay.SubmitAndWait(node.Client, Text(), XahauSubmitOptions.WithoutRecord, TimeSpan.Zero, default));

            await node.AssertNothingArrivedAsync();
        }

        /// <summary>Somebody has passed the token of his validator, which holds a secret key. No copy of it stays in the memory.</summary>
        [TestMethod]
        [DataRow("{\"manifest\":\"AAAA\",\"validation_secret_key\":\"0123\"}")]
        [DataRow("no manifest")]
        public void TestURefusedBytes_AreCleared(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);

            Assert.ThrowsExactly<XahauTransactionException>(() => ManifestRelay.Read(bytes));

            Assert.IsTrue(bytes.All(value => value == 0));
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_ThatHasNoTimeToSubmit_SaysSo()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            node.Intercept = (_, request) => Task.FromResult(request.Command == "fee");

            await Assert.ThrowsExactlyAsync<global::Xrpl.Client.Exceptions.TimeoutException>(() => RelayAsync(node, TimeSpan.FromMilliseconds(200)));

            Assert.AreEqual(0, node.Count("submit"));
        }

        [TestMethod]
        public async Task TestUSubmitAndWait_CancelledSaysWhetherItWasSent()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            using CancellationTokenSource caller = new();
            node.OnSubmit = async (session, request) =>
            {
                await node.AnswerSubmitAsync(session, request);
                caller.CancelAfter(TimeSpan.FromMilliseconds(100));
            };

            XahauOutcomeUnknownException canceled = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => ManifestRelay.SubmitAndWaitAsync(
                    node.Client, Text(), XahauSubmitOptions.WithoutRecord, Observed<int>.Limit, TimeSpan.FromMilliseconds(20), caller.Token));

            Assert.IsInstanceOfType<OperationCanceledException>(canceled.InnerException);
            StringAssert.StartsWith(canceled.Message, "Cancelled");
        }

        [TestMethod]
        public async Task TestURecord_IsGivenBeforeTheManifestIsSent()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;
            XahauPendingTransaction? record = null;
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (pending, _) =>
            {
                await node.Client.Request<JsonNode>("ping");
                Assert.AreEqual(0, node.Count("submit"));
                record = pending;
            });

            XahauTransactionOutcome outcome = await RelayAsync(node, options: options with { FailHard = true });

            Assert.AreEqual(outcome.Transaction.Hash, record!.Hash);
            Assert.AreEqual(Built(), record.Blob);
            Assert.IsNull(record.LastLedgerSequence);
            Assert.IsTrue(node.Sent("submit")["fail_hard"]!.GetValue<bool>());
        }

        [TestMethod]
        public async Task TestUStepThatThrows_SendsNoManifest()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => RelayAsync(
                node, options: XahauSubmitOptions.RecordWith((_, _) => throw new InvalidOperationException("full"))));

            await node.Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(0, node.Count("submit"));
        }

        /// <summary>The fee is fixed, so a limit can only refuse it. A last ledger is not possible.</summary>
        [TestMethod]
        public async Task TestUOptions_ThatAManifestCanHave()
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => RelayAsync(node, options: XahauSubmitOptions.WithoutRecord with { LastLedgerDistance = 20 }));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(
                () => ManifestRelay.SubmitAndWait(node.Client, Text(), null!, Observed<int>.Limit, default));
            await node.AssertNothingArrivedAsync();

            FeeLimitExceededException above = await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                () => RelayAsync(node, options: XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 100 }));
            Assert.AreEqual(100ul, above.LimitDrops);
            Assert.AreEqual(0, node.Count("submit"));

            await using LedgerNode dear = await Node("tesSUCCESS", baseFee: "1000").ConnectAsync();
            dear.AppliedIn = LedgerNode.Before + 1;
            await RelayAsync(dear, options: XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 10_000_000 });
            Assert.AreEqual(1, dear.Count("submit"));
        }

        /// <summary>The wait without an end keeps the promise too: no other exception after something was sent.</summary>
        [TestMethod]
        [DataRow("submit")]
        [DataRow("tx")]
        [DataRow("ledger")]
        public async Task TestUAnyErrorAfterTheManifestWasSent_IsAnUnknownOutcome(string command)
        {
            await using LedgerNode node = await Node("tesSUCCESS").ConnectAsync();
            OutOfMemoryException error = new();

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => ManifestRelay.SubmitAndWaitAsync(
                    TestUSubmitRecord.Failing.From(command, error, node.Client), Text(), XahauSubmitOptions.WithoutRecord,
                    Observed<int>.Limit, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit));

            Assert.AreSame(error, unknown.InnerException);
            Assert.AreEqual(1, node.Count("submit"));
        }

        private static string Text() => TestManifests.Make(Master, Signing);

        private static string Built() => ManifestRelay.Build(Text(), XahauNetwork.Mainnet, BaseFee).Blob;

        private static LedgerNode Node(string answer, string? baseFee = "10")
        {
            LedgerNode node = new(XahauNetwork.Mainnet) { EngineResult = answer };
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "fee")
                    return false;
                string member = baseFee is null ? string.Empty : $"\"base_fee_no_hooks\":\"{baseFee}\",";
                await session.AnswerAsync(request, $$$"""{"drops":{{{{member}}}"base_fee":"10"}}""");
                return true;
            };
            return node;
        }

        [TestMethod]
        public void TestUExplain_DoesNotSayThatTheNodeAppliesWhatFailHardDropped()
        {
            foreach (string result in new[] { "terNO_ACCOUNT", "terINSUF_FEE_B", "tecNO_PERMISSION" })
            {
                string dropped = ManifestRelay.Explain(result, failHard: true).Next!;
                StringAssert.Contains(dropped, "has dropped what it was given", result);
                Assert.IsFalse(dropped.Contains("may also still apply", StringComparison.Ordinal), result);
                Assert.IsFalse(
                    ManifestRelay.Explain(result, failHard: false).Next!.Contains("has dropped", StringComparison.Ordinal), result);
            }
        }

        private static Task<XahauTransactionOutcome> RelayAsync(
            LedgerNode node, TimeSpan? timeout = null, XahauSubmitOptions? options = null)
            => ManifestRelay.SubmitAndWaitAsync(
                node.Client, Text(), options ?? XahauSubmitOptions.WithoutRecord, timeout ?? Observed<int>.Limit, TimeSpan.FromMilliseconds(20), default)
                .WaitAsync(Observed<int>.Limit);

        private static XahauTransactionException AssertRefused(string text, string path)
        {
            XahauTransactionException refused = Assert.ThrowsExactly<XahauTransactionException>(
                () => ManifestRelay.Build(text, XahauNetwork.Mainnet, BaseFee), text);
            Assert.AreEqual(path, refused.Path, refused.Message);
            return refused;
        }

        /// <summary>The same DER signature with <c>n - S</c> for <c>S</c>.</summary>
        private static byte[] WithHighS(byte[] der)
        {
            BigInteger order = BigInteger.Parse(
                "115792089237316195423570985008687907852837564279074904382605163141518161494337");
            int sAt = 4 + der[3];
            BigInteger s = new(der.AsSpan(sAt + 2, der[sAt + 1]), isUnsigned: true, isBigEndian: true);
            byte[] high = (order - s).ToByteArray(isUnsigned: true, isBigEndian: true);
            if ((high[0] & 0x80) != 0)
                high = [0, .. high];
            byte[] r = der[4..sAt];
            return [0x30, (byte)(4 + r.Length + high.Length), 0x02, (byte)r.Length, .. r, 0x02, (byte)high.Length, .. high];
        }
    }
}
