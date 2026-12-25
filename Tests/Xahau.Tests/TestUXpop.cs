using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Imports;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Tests.Integration;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec;
using Xrpl.Core;
using Xrpl.Keypairs;

using XahauXpopTool;

namespace Xahau.Tests
{
    /// <summary>
    /// What can be said of proofs without a node: how they are made, read and analysed, and what the wallet refuses. What the
    /// node does with them is in <c>TestIXpopFixtures</c> and <c>TestIImport</c>.
    /// </summary>
    [TestClass]
    public class TestUXpop
    {
        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");

        private static readonly string Account = Key.DerivedAddress;

        private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new Import { Account = Account, Blob = ImportProofs.For(Account), Issuer = WalletTransactions.One },
        ];

        [TestMethod]
        public void TestUPublisherKey_IsTheOneTheStandTrusts()
        {
            string trusted = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "xahaud-validators.txt"))
                .SkipWhile(line => line != "[import_vl_keys]")
                .Skip(1)
                .Single(line => line.Length > 0);

            // The node compares the text, so the case counts too.
            Assert.AreEqual(TestKeys.Publisher.Master.Id(), trusted);
        }

        [TestMethod]
        public void TestUBuild_RefusesATransactionWithoutASignature()
        {
            JsonObject unsigned = new JsonObject { ["TransactionType"] = "AccountSet" };

            Assert.ThrowsExactly<ArgumentException>(
                () => XpopBuilder.Build(unsigned, "tesSUCCESS", DateTimeOffset.UtcNow.AddYears(1)));
        }

        // Reading

        private static IReadOnlyList<(string Name, string Json)> NodeProofs()
            => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Xpop"), "*.json")
                .Order(StringComparer.Ordinal)
                .Select(file => (Path.GetFileNameWithoutExtension(file), File.ReadAllText(file)))
                .ToList();

        private static readonly HashSet<string> NodeProofsThatLock =
        [
            "AccountSet.w_regular_key", "AccountSet.w_signers",
            "SetRegularKey.w_regular_key_empty", "SetRegularKey.w_signers_empty",
            "SignerListSet.w_regular_key_empty", "SignerListSet.w_signers_empty",
        ];

        [TestMethod]
        public void TestURead_TheProofsOfTheNodeTestsAsTheyAre()
        {
            IReadOnlyList<(string Name, string Json)> proofs = NodeProofs();
            Assert.AreEqual(24, proofs.Count);
            foreach ((string name, string json) in proofs)
            {
                Xpop proof = XpopReader.Read(json);

                // Two of the node's files under SetRegularKey hold a SignerListSet.
                string type = name is "SetRegularKey.w_seed_bad_fee" or "SetRegularKey.w_seed_zero"
                    ? "SignerListSet"
                    : name.Split('.')[0];
                Assert.AreEqual(type, proof.InnerTransaction["TransactionType"]!.GetValue<string>(), name);
                Assert.AreEqual(proof.InnerResult, proof.InnerMetadata["TransactionResult"]!.GetValue<string>(), name);
                Assert.IsTrue(proof.Expires < new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), name);
                Assert.AreEqual(Convert.ToHexString(Encoding.UTF8.GetBytes(json)), proof.Blob, name);
                Assert.AreEqual(proof.Expires, XpopReader.Read(proof.Blob.ToLowerInvariant()).Expires, name);

                Import outer = new() { Account = proof.InnerTransaction["Account"]!.GetValue<string>(), Blob = proof.Blob };
                ImportAnalysis analysis = ImportAnalysis.For(proof, outer, XahauNetwork.Mainnet, null, false);
                List<string> expected = ["expired at"];
                // Signed with another key than the master key, and no key copied.
                if (NodeProofsThatLock.Contains(name))
                    expected.Add("If there is no account on Xahau yet");
                // A key or a list is removed, and the account is not at hand.
                if (name.EndsWith("_empty", StringComparison.Ordinal))
                    expected.Add("last way to sign");
                Assert.AreEqual(expected.Count, analysis.Problems.Count, $"{name}: {string.Join('|', analysis.Problems)}");
                foreach (string part in expected)
                    Assert.IsTrue(analysis.Problems.Any(problem => problem.Contains(part)), $"{name}: {part}");
            }
        }

        /// <summary>Proofs that the main network took: the reader and the rules of the wallet have to take them too.</summary>
        [TestMethod]
        public void TestURead_TheProofsOfTheMainNetwork()
        {
            List<NetworkVector> vectors = NetworkVectors.Transactions.Where(vector => vector.Type == "Import").ToList();
            Assert.AreNotEqual(0, vectors.Count);
            foreach (NetworkVector vector in vectors)
            {
                ImportResponse read = (ImportResponse)NetworkVectors.Transaction(vector.Json);

                Xpop proof = XpopReader.Read(read.Blob!);

                CollectionAssert.AreEqual(
                    Array.Empty<string>(), ImportAnalysis.ProofProblems(proof, read.Account!, 21337).ToArray(), vector.ToString());
            }
        }

        /// <summary>The number 45 is URITokenMint on Xahau: the transaction in a proof is read as one of the XRP Ledger.</summary>
        [TestMethod]
        public void TestURead_TheTransactionWithTheDefinitionsOfTheXrpLedger()
        {
            JsonObject claim = ImportProofs.SetRegularKey(Account);
            claim["TransactionType"] = "XChainAddClaimAttestation";
            claim.Remove("RegularKey");

            Xpop proof = XpopReader.Read(ImportProofs.Hex(ImportProofs.Build(claim)));

            Assert.AreEqual("XChainAddClaimAttestation", proof.InnerTransaction["TransactionType"]!.GetValue<string>());
            Assert.IsTrue(ProtocolDefinitions.Xrpl.TryGetTransactionType("XChainAddClaimAttestation", out int code));
            Assert.AreEqual(45, code);
            StringAssert.Contains(Analyze(proof).Problems.First(), "XChainAddClaimAttestation of the XRP Ledger");
        }

        [TestMethod]
        public void TestURead_GivesCopies()
        {
            Xpop proof = XpopReader.Read(ImportProofs.For(Account));

            proof.InnerTransaction["Account"] = "changed";
            proof.InnerMetadata["TransactionResult"] = "changed";

            Assert.AreEqual(Account, proof.InnerTransaction["Account"]!.GetValue<string>());
            Assert.AreEqual("tesSUCCESS", proof.InnerMetadata["TransactionResult"]!.GetValue<string>());
        }

        private static JsonObject Proof() => ImportProofs.Build(ImportProofs.SetRegularKey(Account));

        private static string With(Action<JsonObject> change)
        {
            JsonObject proof = Proof();
            change(proof);
            return proof.ToJsonString();
        }

        private static string WithList(Action<JsonObject> change) => With(proof =>
        {
            JsonObject unl = proof["validation"]!["unl"]!.AsObject();
            JsonObject list = JsonNode.Parse(Convert.FromBase64String(unl["blob"]!.GetValue<string>()))!.AsObject();
            change(list);
            unl["blob"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(list.ToJsonString()));
        });

        private static string WithBytes(string member, Func<string, string> change) => With(proof =>
        {
            JsonObject transaction = proof["transaction"]!.AsObject();
            transaction[member] = change(transaction[member]!.GetValue<string>());
        });

        [TestMethod]
        public void TestURead_SaysWhereWhatItRefusesIs()
        {
            List<(string Place, string Text)> refused =
            [
                ("", ""),
                ("", "  "),
                ("", "ABC"),
                ("", "ZZ"),
                ("", "FFFE"),
                ("", "[]"),
                ("", "5B5D"),
                ("", "{"),
                ("", "{\"ledger\":1,\"ledger\":2}"),
                ("", new string('A', 2 * XpopReader.MaxBytes + 2)),
                ("", "{\"a\":\"" + new string('a', XpopReader.MaxBytes) + "\"}"),
                ("", "{\"a\":" + new string('[', 10_000) + new string(']', 10_000) + "}"),
                ("", "{\"\\ud800\":1}"),
                ("", "{\"a\":\"\ud800\"}"),
                ("ledger", "{}"),
                ("ledger", With(p => p["ledger"] = 5)),
                ("transaction", With(p => p.Remove("transaction"))),
                ("validation", With(p => p["validation"] = new JsonArray())),
                ("ledger.acroot", With(p => p["ledger"]!["acroot"] = "AB")),
                ("ledger.txroot", With(p => p["ledger"]!["txroot"] = new string('G', 64))),
                ("ledger.phash", With(p => p["ledger"]!["phash"] = 5)),
                ("ledger.close", With(p => p["ledger"]!["close"] = -1)),
                ("ledger.index", With(p => p["ledger"]!["index"] = 2147483648L)),
                ("ledger.pclose", With(p => p["ledger"]!["pclose"] = 1.5)),
                ("ledger.cres", With(p => p["ledger"]!["cres"] = 256)),
                ("ledger.flags", With(p => p["ledger"]!["flags"] = "0")),
                ("ledger.coins", With(p => p["ledger"]!["coins"] = "1x")),
                ("ledger.coins", With(p => p["ledger"]!["coins"] = "18446744073709551616")),
                ("transaction.blob", WithBytes("blob", _ => "ABC")),
                ("transaction.blob", WithBytes("blob", _ => "")),
                ("transaction.blob", WithBytes("blob", hex => hex + "00")),
                ("transaction.blob", WithBytes("blob", hex => hex[..^10])),
                // The same field twice.
                ("transaction.blob", WithBytes("blob", hex => hex + "2400000007")),
                ("transaction.blob", WithBytes("blob", _ => string.Concat(Enumerable.Repeat("EA", 5000)))),
                ("transaction.meta", WithBytes("meta", _ => "FFFFFFFF")),
                ("transaction.meta", WithBytes("meta", _ => "201C00000000")),
                // A result that is neither tesSUCCESS nor a tec code.
                ("transaction.meta", WithBytes("meta", hex => hex[..^2] + "01")),
                ("transaction.proof", With(p => p["transaction"]!["proof"] = "x")),
                ("transaction.proof", With(p => p["transaction"]!["proof"]!.AsArray().RemoveAt(0))),
                ("transaction.proof[3]", With(p => p["transaction"]!["proof"]![3] = 5)),
                ("transaction.proof.hash", With(p => p["transaction"]!["proof"] = new JsonObject())),
                ("validation.data", With(p => p["validation"]!["data"]!.AsObject()["0"] = "AB")),
                ("validation.unl", With(p => p["validation"]!["unl"]!["extra"] = 5)),
                ("validation.unl.public_key", With(p => p["validation"]!["unl"]!["public_key"] = "ED00")),
                ("validation.unl.manifest", With(p => p["validation"]!["unl"]!["manifest"] = "a b=")),
                ("validation.unl.blob", With(p => p["validation"]!["unl"]!["blob"] = "A=BC")),
                ("validation.unl.blob", With(p => p["validation"]!["unl"]!["blob"] = "/w==")),
                ("validation.unl.blob", With(p => p["validation"]!["unl"]!["blob"] = "NQ==")),
                ("validation.unl.blob", With(p => p["validation"]!["unl"]!["blob"] = "ew==")),
                ("validation.unl.signature", With(p => p["validation"]!["unl"]!["signature"] = "x")),
                ("validation.unl.version", With(p => p["validation"]!["unl"]!.AsObject().Remove("version"))),
                ("validation.unl.blob.sequence", WithList(l => l["sequence"] = -1)),
                ("validation.unl.blob.expiration", WithList(l => l.Remove("expiration"))),
                ("validation.unl.blob.expiration", WithList(l => l["expiration"] = 4294967296L)),
                ("validation.unl.blob.expiration", WithList(l => l["effective"] = int.MaxValue)),
                ("validation.unl.blob.effective", WithList(l => l["effective"] = "1")),
                ("validation.unl.blob.validators", WithList(l => l["validators"] = 1)),
            ];

            List<string> wrong = new();
            foreach ((string place, string text) in refused)
            {
                string shown = text.Length > 60 ? text[..60] : text;
                try
                {
                    XpopReader.Read(text);
                    wrong.Add($"{place}: read {shown}");
                }
                catch (XpopException e)
                {
                    if (e.Place != place)
                        wrong.Add($"{place}: said {e.Place}, {e.Message}");
                }
                catch (Exception e)
                {
                    wrong.Add($"{place}: {e.GetType().Name} {e.Message}");
                }
            }
            Assert.AreEqual(string.Empty, string.Join('\n', wrong));
            Assert.ThrowsExactly<ArgumentNullException>(() => XpopReader.Read(null!));
        }

        /// <summary>Bytes changed at random are read or refused with the one exception, and reading ends.</summary>
        [TestMethod]
        [DataRow("blob")]
        [DataRow("meta")]
        [DataRow("")]
        public void TestURead_RefusesDamagedBytesWithOneException(string member)
        {
            // A fixed seed, so that a failure can be repeated.
            Random random = new(7);
            JsonObject proof = Proof();
            byte[] whole = Encoding.UTF8.GetBytes(proof.ToJsonString());
            byte[] inner = member.Length == 0 ? whole : Convert.FromHexString(proof["transaction"]![member]!.GetValue<string>());
            int read = 0;
            int refused = 0;
            for (int i = 0; i < 3000; i++)
            {
                byte[] damaged = (byte[])inner.Clone();
                for (int changes = random.Next(1, 5); changes > 0; changes--)
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                if (i % 3 == 0)
                    damaged = damaged[..random.Next(damaged.Length)];
                if (member.Length > 0)
                    proof["transaction"]![member] = Convert.ToHexString(damaged);

                string text = member.Length == 0 ? Convert.ToHexString(damaged) : proof.ToJsonString();
                try
                {
                    Analyze(XpopReader.Read(text));
                    read++;
                }
                catch (XpopException)
                {
                    refused++;
                }
                catch (Exception e)
                {
                    Assert.Fail($"{e.GetType().Name} for {text}: {e}");
                }
            }
            // Otherwise the damage proves one side only.
            Assert.IsTrue(read > 0 && refused > 0, $"{read} read, {refused} refused");
        }

        // Analysis

        private static ImportAnalysis Analyze(
            Xpop proof, AccountRootEntry? account = null, bool isMissing = false, Func<Import, Import>? outer = null,
            DateTimeOffset? now = null)
        {
            Import import = new() { Account = Account, Blob = proof.Blob };
            return ImportAnalysis.For(
                proof, outer is null ? import : outer(import), XahauNetwork.Mainnet, account, isMissing, now ?? Now);
        }

        private static Xpop Read(Action<JsonObject>? change = null, string result = "tesSUCCESS", string? seed = null)
        {
            JsonObject transaction = ImportProofs.SetRegularKey(Account);
            change?.Invoke(transaction);
            if (seed is not null)
                transaction = XpopFixtures.Sign(transaction, seed);
            return XpopReader.Read(ImportProofs.Hex(ImportProofs.Build(transaction, result)));
        }

        private static void AccountSet(JsonObject transaction)
        {
            transaction["TransactionType"] = "AccountSet";
            transaction.Remove("RegularKey");
        }

        private static AccountRootEntry Root(
            uint? importSequence = null, AccountRootFlags? flags = 0, string? regularKey = null, long drops = 50_000_000,
            uint ownerCount = 0)
            => new()
            {
                Account = Account,
                Sequence = 12,
                Flags = (uint?)flags,
                RegularKey = regularKey,
                ImportSequence = importSequence,
                Balance = XahauAmount.Native(drops),
                OwnerCount = ownerCount,
            };

        /// <summary>Exactly one problem, and it names the rule.</summary>
        private static void AssertProblem(ImportAnalysis analysis, string rule)
        {
            Assert.AreEqual(1, analysis.Problems.Count, string.Join('\n', analysis.Problems));
            StringAssert.Contains(analysis.Problems[0], rule);
        }

        [TestMethod]
        public void TestUAnalysis_SaysUnknownWithoutTheAccount()
        {
            ImportAnalysis analysis = Analyze(Read());

            Assert.IsNull(analysis.CreatesAccount);
            Assert.IsNull(analysis.DisablesMasterKey);
            Assert.AreEqual(WalletTransactions.One, analysis.Keys!.RegularKey);
            Assert.AreEqual(0ul, analysis.CreditedDrops);
            Assert.AreEqual(0, analysis.Problems.Count);
        }

        [TestMethod]
        public void TestUAnalysis_TellsWhetherTheAccountIsMade()
        {
            ImportAnalysis missing = Analyze(Read(), isMissing: true);
            ImportAnalysis existing = Analyze(Read(), Root());

            Assert.AreEqual(true, missing.CreatesAccount);
            // The test key is not the master key of the account.
            Assert.AreEqual(true, missing.DisablesMasterKey);
            Assert.AreEqual(false, existing.CreatesAccount);
            Assert.AreEqual(false, existing.DisablesMasterKey);
            Assert.AreEqual(0, missing.Problems.Count + existing.Problems.Count);
        }

        [TestMethod]
        public void TestUAnalysis_TellsTheKeysThatAreCopied()
        {
            ImportedKeys removed = Analyze(Read(t => t.Remove("RegularKey"))).Keys!;
            ImportedKeys list = Analyze(Read(t =>
            {
                t["TransactionType"] = "SignerListSet";
                t.Remove("RegularKey");
                t["SignerQuorum"] = 2;
                t["SignerEntries"] = new JsonArray(
                    new JsonObject { ["SignerEntry"] = new JsonObject { ["Account"] = WalletTransactions.One, ["SignerWeight"] = 1 } },
                    new JsonObject
                    {
                        ["SignerEntry"] = new JsonObject
                        {
                            ["Account"] = WalletTransactions.Two,
                            ["SignerWeight"] = 3,
                            ["WalletLocator"] = WalletTransactions.Hash,
                        },
                    });
            })).Keys!;
            ImportedKeys noList = Analyze(Read(t =>
            {
                t["TransactionType"] = "SignerListSet";
                t.Remove("RegularKey");
                t["SignerQuorum"] = 0;
            })).Keys!;

            Assert.IsTrue(removed.RemovesRegularKey);
            Assert.IsNull(removed.RegularKey);
            Assert.AreEqual(2u, list.SignerQuorum);
            CollectionAssert.AreEqual(
                new[] { $"{WalletTransactions.One} 1 ", $"{WalletTransactions.Two} 3 {WalletTransactions.Hash}" },
                list.Signers.Select(s => $"{s.Account} {s.SignerWeight} {s.WalletLocator}").ToArray());
            Assert.IsTrue(noList.RemovesSignerList);
            Assert.AreEqual(0, noList.Signers.Count);
            Assert.IsNull(Analyze(Read(AccountSet)).Keys);
            Assert.IsNull(Analyze(Read(result: "tecNO_PERMISSION")).Keys);
        }

        [TestMethod]
        public void TestUAnalysis_WarnsOfAnAccountThatNobodyCouldSignFor()
        {
            ImportAnalysis missing = Analyze(Read(AccountSet), isMissing: true);
            ImportAnalysis unknown = Analyze(Read(AccountSet));
            ImportAnalysis tec = Analyze(Read(result: "tecNO_PERMISSION"), isMissing: true);
            ImportAnalysis removal = Analyze(Read(t => t.Remove("RegularKey")), isMissing: true);

            AssertProblem(missing, "tefIMPORT_BLACKHOLED");
            AssertProblem(unknown, "If there is no account on Xahau yet");
            AssertProblem(tec, "tefIMPORT_BLACKHOLED");
            AssertProblem(removal, "tefIMPORT_BLACKHOLED");
            Assert.AreEqual(0, Analyze(Read(AccountSet), Root()).Problems.Count);
        }

        [TestMethod]
        public void TestUAnalysis_WarnsOfKeysThatABlackholedAccountCannotTake()
        {
            AssertProblem(
                Analyze(Read(), Root(flags: AccountRootFlags.DisableMaster)), "blackholed and takes no keys");
            AssertProblem(
                Analyze(Read(), Root(flags: AccountRootFlags.DisableMaster, regularKey: SigningRules.ZeroAccount)),
                "tefIMPORT_BLACKHOLED");
            AssertProblem(
                Analyze(
                    Read(t => t.Remove("RegularKey")),
                    Root(flags: AccountRootFlags.DisableMaster, regularKey: WalletTransactions.Two)),
                "removes the regular key");
            Assert.AreEqual(
                0, Analyze(Read(), Root(flags: AccountRootFlags.DisableMaster, regularKey: WalletTransactions.Two)).Problems.Count);
        }

        [TestMethod]
        public void TestUAnalysis_NamesTheRuleThatIsBroken()
        {
            AssertProblem(Analyze(Read(), Root(importSequence: 7)), "tefPAST_IMPORT_SEQ");
            Assert.AreEqual(0, Analyze(Read(), Root(importSequence: 6)).Problems.Count);
            AssertProblem(Analyze(Read(), outer: i => i with { Blob = "7B7D" }), "not this proof");
            AssertProblem(Analyze(Read(), outer: i => i with { Issuer = Account }), "another account than the sender");
            AssertProblem(Analyze(Read(), isMissing: true, outer: i => i with { Issuer = WalletTransactions.One }), "terNO_ACCOUNT");
            AssertProblem(Analyze(Read(), isMissing: true, outer: i => i with { Sequence = 5 }), "Sequence 0 and no ticket");
            AssertProblem(Analyze(Read(), isMissing: true, outer: i => i with { Fee = XahauAmount.Native(10) }), "temBAD_FEE");
            AssertProblem(Analyze(Read(), Root(), outer: i => i with { Sequence = 0 }), "tefPAST_SEQ");
            AssertProblem(Analyze(Read(), Root(), outer: i => i with { Fee = XahauAmount.Native(0) }), "telINSUF_FEE_P");
            AssertProblem(Analyze(Read(t => t["OperationLimit"] = 21338)), "telWRONG_NETWORK");
            AssertProblem(Analyze(Read(t => t.Remove("OperationLimit"))), "no OperationLimit");
            AssertProblem(Analyze(Read(t => t["NetworkID"] = 1)), "has a NetworkID");
            AssertProblem(Analyze(Read(t => t["TicketSequence"] = 4)), "uses a ticket");
            AssertProblem(Analyze(Read(t => t["Account"] = WalletTransactions.Two)), "another account");
            AssertProblem(Analyze(Read(t => t["Fee"] = "0")), "not above zero");
            AssertProblem(Analyze(Read(), now: Now.AddYears(2)), "expired at");
            AssertProblem(Analyze(Read(), now: new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero)), "not valid before");
        }

        [TestMethod]
        public void TestUAnalysis_RefusesArgumentsThatContradictEachOther()
        {
            Xpop proof = Read();

            Assert.ThrowsExactly<ArgumentException>(() => Analyze(proof, Root(), isMissing: true));
            Assert.ThrowsExactly<ArgumentException>(() => Analyze(proof, new AccountRootEntry { Account = WalletTransactions.Two }));
        }

        // The wallet

        /// <summary>The wallet of the account with the key that signs the proofs here, as its regular key.</summary>
        private static XahauWallet RegularKeyWallet() => new(LedgerKey.FromSeed(ImportProofs.Seed), XahauNetwork.Mainnet, Account);

        private static XahauTransactionException? Refusal(Xpop proof, uint sequence = 7, XahauWallet? signer = null)
        {
            XahauWallet wallet = signer ?? RegularKeyWallet();
            JsonObject transaction = WalletTransactions.Make(
                "Import", Account, $"\"Blob\":\"{proof.Blob}\",\"Sequence\":{sequence},\"Fee\":\"{(sequence == 0 ? 0 : 12)}\"");
            try
            {
                wallet.Sign(transaction);
                return null;
            }
            catch (XahauTransactionException e)
            {
                Assert.AreEqual("Blob", e.Path, e.Message);
                return e;
            }
        }

        [TestMethod]
        public void TestUWallet_RefusesAProofThatIsNotForThisNetworkAndAccount()
        {
            Assert.IsNull(Refusal(Read()));
            StringAssert.Contains(Refusal(Read(t => t["OperationLimit"] = 21338))!.Message, "telWRONG_NETWORK");
            StringAssert.Contains(Refusal(Read(t => t["Account"] = WalletTransactions.Two))!.Message, "another account");
            StringAssert.Contains(Refusal(Read(t => t["NetworkID"] = 1))!.Message, "NetworkID");
            StringAssert.Contains(Refusal(Read(t => t["TicketSequence"] = 4))!.Message, "ticket");

            JsonObject damaged = WalletTransactions.Make("Import", Account, "\"Blob\":\"7B7D\"");
            XahauTransactionException refused = Assert.ThrowsExactly<XahauTransactionException>(
                () => new XahauWallet(Key, XahauNetwork.Mainnet).Sign(damaged));
            StringAssert.Contains(refused.Message, "ledger: The member is missing.");
        }

        /// <summary>
        /// Before the number is filled in, nobody knows whether it is a first import: autofill and <c>Check</c> must not refuse what
        /// an account that exists takes.
        /// </summary>
        [TestMethod]
        public void TestUWallet_DoesNotTakeAnImportWithoutASequenceForAFirstOne()
        {
            JsonObject import = WalletTransactions.Make("Import", Account, $"\"Blob\":\"{Read(AccountSet).Blob}\",\"Sequence\":null");

            XahauWallet.Check(import, XahauNetwork.Mainnet);

            import["Sequence"] = 0;
            Assert.ThrowsExactly<XahauTransactionException>(() => XahauWallet.Check(import, XahauNetwork.Mainnet));
        }

        /// <summary>Whether it has expired and what the account holds is for the ledger to say.</summary>
        [TestMethod]
        public void TestUWallet_LeavesToTheNodeWhatTheLedgerDecides()
        {
            Xpop expired = XpopReader.Read(ImportProofs.Hex(ImportProofs.Build(
                ImportProofs.SetRegularKey(Account), expires: DateTimeOffset.UtcNow.AddDays(-1))));

            Assert.IsNull(Refusal(expired));
        }

        [TestMethod]
        public void TestUWallet_RefusesAFirstImportThatWouldLockTheAccount()
        {
            Xpop locks = Read(AccountSet);

            StringAssert.Contains(Refusal(locks, sequence: 0)!.Message, "Nobody could ever sign for it");
            // For an account that exists the keys stay as they are.
            Assert.IsNull(Refusal(locks));

            string seed = XrplKeypairs.GenerateSeed(WalletTransactions.Entropy, "ed25519");
            Xpop byMaster = Read(t =>
            {
                AccountSet(t);
                t["Account"] = Account;
            }, seed: seed);
            Assert.AreEqual(Account, XrplKeypairs.DeriveAddress(byMaster.InnerTransaction["SigningPubKey"]!.GetValue<string>()));
            Assert.IsNull(Refusal(byMaster, sequence: 0, signer: new XahauWallet(Key, XahauNetwork.Mainnet)));
            Assert.AreEqual(false, Analyze(byMaster, isMissing: true).DisablesMasterKey);
        }

        // Ways to lose control of the account

        private static readonly string[] NobodysKeys = Enumerable.Range(0, 3)
            .Select(number => XrplCodec.EncodeAccountID([.. new byte[19], (byte)number]))
            .ToArray();

        private static void SignerList(JsonObject transaction, uint quorum)
        {
            transaction["TransactionType"] = "SignerListSet";
            transaction.Remove("RegularKey");
            transaction["SignerQuorum"] = quorum;
            if (quorum > 0)
            {
                transaction["SignerEntries"] = new JsonArray(
                    new JsonObject { ["SignerEntry"] = new JsonObject { ["Account"] = WalletTransactions.One, ["SignerWeight"] = 1 } });
            }
        }

        [TestMethod]
        public void TestUAnalysis_WarnsOfTheRemovalOfTheLastWayToSign()
        {
            Xpop removal = Read(t => SignerList(t, 0));

            AssertProblem(Analyze(removal, Root(flags: AccountRootFlags.DisableMaster)), "last way to sign");
            AssertProblem(
                Analyze(removal, Root(flags: AccountRootFlags.DisableMaster, regularKey: NobodysKeys[1])), "last way to sign");
            Assert.AreEqual(
                0,
                Analyze(removal, Root(flags: AccountRootFlags.DisableMaster, regularKey: WalletTransactions.Two)).Problems.Count);
            Assert.AreEqual(0, Analyze(removal, Root()).Problems.Count);
            // Unknown: without the account, and without its flags. Without a number it could be a first import too.
            AssertProblem(Analyze(removal, outer: i => i with { Sequence = 7 }), "last way to sign");
            Assert.AreEqual(2, Analyze(removal).Problems.Count);
            AssertProblem(Analyze(removal, Root(flags: null)), "last way to sign");
            AssertProblem(
                Analyze(Read(t => t.Remove("RegularKey")), Root(flags: null, regularKey: WalletTransactions.Two)),
                "last way to sign");
        }

        [TestMethod]
        public void TestUAnalysis_TakesAKeyOfNobodyForNoKey()
        {
            foreach (string nobody in NobodysKeys)
            {
                Xpop proof = Read(t => t["RegularKey"] = nobody);

                AssertProblem(Analyze(proof, isMissing: true), "tefIMPORT_BLACKHOLED");
                AssertProblem(
                    Analyze(proof, Root(flags: AccountRootFlags.DisableMaster, regularKey: WalletTransactions.Two)),
                    "last way to sign");
                StringAssert.Contains(Refusal(proof, sequence: 0)!.Message, "a key that nobody holds");
            }
        }

        [TestMethod]
        public void TestUAnalysis_WarnsOfASignerListThatTheReserveDoesNotPay()
        {
            Xpop list = Read(t => SignerList(t, 1));

            // The base reserve and one object are 1.2 XAH.
            AssertProblem(Analyze(list, Root(drops: 1_100_000)), "reserve");
            AssertProblem(Analyze(list, Root(drops: 1_500_000, ownerCount: 2)), "reserve");
            Assert.AreEqual(0, Analyze(list, Root(drops: 1_200_000)).Problems.Count);
            StringAssert.Contains(Analyze(list, Root(drops: 1_100_000)).Problems[0], "are assumed");
            ImportAnalysis given = ImportAnalysis.For(
                list, new Import { Account = Account, Blob = list.Blob }, XahauNetwork.Mainnet, Root(drops: 1_100_000), false,
                new FeeSettingsEntry
                {
                    ReserveBaseDrops = XahauAmount.Native(1_000_000),
                    ReserveIncrementDrops = XahauAmount.Native(200_000),
                });
            AssertProblem(given, "reserve");
            Assert.IsFalse(given.Problems[0].Contains("assumed"));
            // The fee is paid first.
            AssertProblem(
                Analyze(list, Root(drops: 1_200_000), outer: i => i with { Fee = XahauAmount.Native(100) }), "reserve");
        }

        [TestMethod]
        public void TestUAnalysis_SpeaksOfAMissingAccountOnlyWithTheSequenceZero()
        {
            Xpop locks = Read(AccountSet);

            ImportAnalysis numbered = Analyze(locks, outer: i => i with { Sequence = 7 });
            Assert.AreEqual(0, numbered.Problems.Count, string.Join('\n', numbered.Problems));
            Assert.AreEqual(false, numbered.CreatesAccount);
            AssertProblem(Analyze(locks, outer: i => i with { Sequence = 0 }), "If there is no account on Xahau yet");
        }

        // What the node does not read

        [TestMethod]
        public void TestUAnalysis_ReadsTheProofWithTheTablesOfTheNode()
        {
            JsonObject proof = Proof();
            // A field of the XRP Ledger that Xahau does not have, in the metadata.
            proof["transaction"]!["meta"] = new ProtocolCodec(ProtocolDefinitions.Xrpl).Encode(new JsonObject
            {
                ["TransactionIndex"] = 0,
                ["AffectedNodes"] = new JsonArray(new JsonObject
                {
                    ["ModifiedNode"] = new JsonObject
                    {
                        ["LedgerEntryType"] = "AccountRoot",
                        ["LedgerIndex"] = WalletTransactions.Hash,
                        ["FinalFields"] = new JsonObject { ["LoanSequence"] = 1 },
                    },
                }),
                ["TransactionResult"] = "tesSUCCESS",
            });

            AssertProblem(Analyze(XpopReader.Read(ImportProofs.Hex(proof))), "metadata");
            // A field that the type does not have, and one that it lacks.
            AssertProblem(Analyze(Read(t => t["Domain"] = "6162")), "Domain");
            AssertProblem(
                Analyze(Read(t =>
                {
                    SignerList(t, 1);
                    t.Remove("SignerQuorum");
                })),
                "SignerQuorum");
            AssertProblem(Analyze(Read(t => t.Remove("Sequence"))), "Sequence");
        }

        /// <summary>The node reads both as numbers, so a name that only the XRP Ledger has is no reason to refuse.</summary>
        [TestMethod]
        [DataRow("Vault", "tesSUCCESS")]
        [DataRow("AccountRoot", "tecNO_SPONSOR_PERMISSION")]
        public void TestUAnalysis_TakesCodesThatXahauHasNoNameFor(string entry, string result)
        {
            JsonObject proof = ImportProofs.Build(
                ImportProofs.SignedBy(ImportProofs.SetRegularKey(Account), LedgerKey.FromSeed(ImportProofs.Seed).PublicKey), result);
            proof["transaction"]!["meta"] = new ProtocolCodec(ProtocolDefinitions.Xrpl).Encode(new JsonObject
            {
                ["TransactionIndex"] = 0,
                ["AffectedNodes"] = new JsonArray(new JsonObject
                {
                    ["ModifiedNode"] = new JsonObject
                    {
                        ["LedgerEntryType"] = entry,
                        ["LedgerIndex"] = WalletTransactions.Hash,
                    },
                }),
                ["TransactionResult"] = result,
            });
            Xpop read = XpopReader.Read(ImportProofs.Hex(proof));

            ImportAnalysis analysis = Analyze(read, Root());

            Assert.AreEqual(0, analysis.Problems.Count, string.Join('\n', analysis.Problems));
            Assert.AreEqual(result, read.InnerMetadata["TransactionResult"]!.GetValue<string>());
            Assert.IsNull(Refusal(read));
        }

        [TestMethod]
        public void TestUWallet_TakesTheTypeByItsNumberToo()
        {
            JsonObject import = WalletTransactions.Make("Import", Account, $"\"Blob\":\"{Read(AccountSet).Blob}\",\"Sequence\":null");
            import["TransactionType"] = 97;

            XahauWallet.Check(import, XahauNetwork.Mainnet);
        }

        [TestMethod]
        public void TestUAnalysis_RefusesEmittedAndPseudoTransactions()
        {
            AssertRefusedByBoth(Read(t => t["EmitDetails"] = new JsonObject
            {
                ["EmitGeneration"] = 1,
                ["EmitBurden"] = "1",
                ["EmitParentTxnID"] = WalletTransactions.Hash,
                ["EmitNonce"] = WalletTransactions.Hash,
                ["EmitHookHash"] = WalletTransactions.Hash,
            }), "emitted or a pseudo");
            AssertRefusedByBoth(Read(t =>
            {
                t["TransactionType"] = "EnableAmendment";
                t.Remove("RegularKey");
                t["Amendment"] = WalletTransactions.Hash;
                t["LedgerSequence"] = 3;
            }), "emitted or a pseudo");

            static void AssertRefusedByBoth(Xpop proof, string rule)
            {
                Assert.IsTrue(Analyze(proof).Problems.Any(problem => problem.Contains(rule)), rule);
                StringAssert.Contains(Refusal(proof)!.Message, rule);
            }
        }

        // The signers of the transaction in the proof

        private static Xpop ReadSignedBy(params LedgerKey[] keys)
        {
            JsonObject transaction = ImportProofs.SetRegularKey(Account);
            AccountSet(transaction);
            return XpopReader.Read(ImportProofs.Hex(ImportProofs.Build(ImportProofs.SignedByList(
                transaction, keys.Select(key => (key.DerivedAddress, key.PublicKey)).ToArray()))));
        }

        [TestMethod]
        public void TestUWallet_TakesAProofSignedBySeveralFromItsSignersOnly()
        {
            using LedgerKey one = LedgerKey.FromEntropy(Enumerable.Repeat((byte)2, 16).ToArray(), "ed25519");
            using LedgerKey two = LedgerKey.FromEntropy(Enumerable.Repeat((byte)3, 16).ToArray(), "secp256k1");
            using LedgerKey stranger = LedgerKey.FromEntropy(Enumerable.Repeat((byte)4, 16).ToArray(), "ed25519");
            Xpop proof = ReadSignedBy(one, two);
            JsonObject import = WalletTransactions.Make("Import", Account, $"\"Blob\":\"{proof.Blob}\"");

            string blob = XahauWallet.Combine(
                new XahauWallet(one, XahauNetwork.Mainnet).SignFor(import).Blob,
                new XahauWallet(two, XahauNetwork.Mainnet).SignFor(import).Blob).Blob;

            Assert.AreNotEqual(0, blob.Length);
            // A quorum on the ledger does not count here.
            XahauTransactionException missing = Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Combine(new XahauWallet(one, XahauNetwork.Mainnet).SignFor(import).Blob));
            Assert.AreEqual("Signers", missing.Path);
            StringAssert.Contains(missing.Message, "Every signer of the transaction in the proof");
            Assert.AreEqual(true, Analyze(proof, isMissing: true).DisablesMasterKey);
            AssertOtherSigner(() => new XahauWallet(stranger, XahauNetwork.Mainnet).SignFor(import));
            // The key of a signer under another account.
            AssertOtherSigner(() => new XahauWallet(one, XahauNetwork.Mainnet, stranger.DerivedAddress).SignFor(import));
            // One signature, although several signed the proof.
            AssertOtherSigner(() => RegularKeyWallet().Sign(import));
            AssertProblem(Analyze(ReadSignedBy(one), Root()), "fewer than two signers");
            StringAssert.Contains(Refusal(ReadSignedBy(one))!.Message, "fewer than two signers");
        }

        [TestMethod]
        public void TestUWallet_RefusesAProofThatAnotherKeySigned()
        {
            Xpop proof = Read();
            JsonObject import = WalletTransactions.Make("Import", Account, $"\"Blob\":\"{proof.Blob}\"");

            AssertOtherSigner(() => new XahauWallet(Key, XahauNetwork.Mainnet).Sign(import));
            AssertOtherSigner(() => RegularKeyWallet().Sign(WalletTransactions.Change(
                import.DeepClone().AsObject(), $"\"Blob\":\"{ReadSignedBy(Key, Key).Blob}\"")));
            // One of several signers, although one key signed the proof.
            AssertOtherSigner(() => new XahauWallet(
                LedgerKey.FromSeed(ImportProofs.Seed), XahauNetwork.Mainnet).SignFor(import));
            // The regular key of another account signs for it.
            Assert.IsNull(Refusal(proof));
        }

        private static void AssertOtherSigner(Func<XahauSignature> sign)
        {
            XahauTransactionException refused = Assert.ThrowsExactly<XahauTransactionException>(() => sign());
            Assert.AreEqual(XahauRefusalReason.OtherSigner, refused.Reason, refused.Message);
        }

        [TestMethod]
        public void TestUWallet_LetsASignerListAloneKeepTheNewAccountOpen()
        {
            Assert.IsNull(Refusal(Read(t => SignerList(t, 1)), sequence: 0));

            StringAssert.Contains(Refusal(Read(result: "tecNO_PERMISSION"), sequence: 0)!.Message, "Nobody could ever sign");
            StringAssert.Contains(Refusal(Read(t => t.Remove("RegularKey")), sequence: 0)!.Message, "Nobody could ever sign");
        }
    }
}
