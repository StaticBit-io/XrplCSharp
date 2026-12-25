extern alias wallet;

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using wallet::Xahau.Examples;
using wallet::Xahau.Examples.Wallet;
using Xahau.Client;
using Xahau.Tests.Integration;
using Xahau.Utils;

using Xrpl.Keypairs;

namespace Xahau.Tests
{
    /// <summary>
    /// What the two example programs do when something is wrong: with their record, their folder, their arguments and the
    /// network. Against scripted nodes, so that no stand is needed.
    /// </summary>
    [TestClass]
    public class TestUExamples
    {
        private const string Receiver = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        private const string Hash = "1111111111111111111111111111111111111111111111111111111111111111";
        private const string OtherHash = "2222222222222222222222222222222222222222222222222222222222222222";

        private DirectoryInfo _folder = null!;

        [TestInitialize]
        public void Create() => _folder = Directory.CreateTempSubdirectory("xahau-examples");

        [TestCleanup]
        public void Delete() => _folder.Delete(recursive: true);

        [TestMethod]
        public async Task TestUWallet_ARecordIsFoundFromAnotherFolder()
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            // No answer: the wallet waits, and is ended as by a crash.
            node.OnSubmit = (_, _) => Task.CompletedTask;
            (string seed, _) = NewAccount();
            string data = Folder("data");
            string[] send = ["send", Receiver, "1", "--server", node.Url];
            string record;
            using (ExampleProcess first = ExampleProcess.StartIn(Folder("one"), data, "Wallet", seed, send))
            {
                await first.WaitForAsync("sending:");
                record = Regex.Match(first.Output, @"record:\s+(.+pending\.json)").Groups[1].Value;
                first.Kill();
            }

            try
            {
                using ExampleProcess second = ExampleProcess.StartIn(Folder("two"), data, "Wallet", seed, send);
                await second.EndAsync(2);
                StringAssert.Contains(second.Output, "Sending now could pay twice");
                // The advice can be followed as it is.
                StringAssert.Matches(second.Output, new Regex(@"resume r\w+ --network testnet --server \S+ --state "".+"""));
                Assert.IsTrue(File.Exists(record), $"no record was named: {record}");
            }
            finally
            {
                // On Windows the record is in the folder of the real user.
                File.Delete(record);
                File.Delete(record.Replace("xahau-wallet-", "xahau-", StringComparison.Ordinal)
                    .Replace(".pending.json", ".lock", StringComparison.Ordinal));
            }
        }

        [TestMethod]
        public async Task TestUWallet_ARecordThatCannotBeRemovedKeepsTheOutcome()
        {
            (PendingStore store, _) = Stored(Hash);

            int exit = await Payments.FollowAsync(store, "resume", () =>
            {
                // A folder in the place of the file: deleting it fails on every system.
                File.Delete(store.Path);
                Directory.CreateDirectory(store.Path);
                throw new XahauTransactionFailedException("refused", Hash, "temBAD_AMOUNT");
            });

            Assert.AreEqual(Exit.Failed, exit);
        }

        [TestMethod]
        public async Task TestUWallet_AnErrorAfterTheSubmissionBeganKeepsTheRecord()
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            node.OnSubmit = (session, request) => session.FailAsync(request, "invalidTransaction");
            (string seed, _) = NewAccount();

            string output = await ExampleProcess.RunAsync(
                "Wallet", seed, Exit.Unknown, null, "send", Receiver, "1", "--server", node.Url, "--state", _folder.FullName);

            StringAssert.Contains(output, "The record stays");
            Assert.IsFalse(output.Contains("Nothing was sent", StringComparison.Ordinal), output);
            Assert.AreEqual(1, _folder.GetFiles("*.pending.json").Length);
        }

        [TestMethod]
        public async Task TestUWallet_AResumeThatCannotRunSaysNothingAboutSending()
        {
            // A node of another network than the one that is asked for.
            await using LedgerNode node = new(XahauNetwork.Mainnet);
            (_, string account) = NewAccount();

            string output = await ExampleProcess.RunAsync(
                "Wallet", null, Exit.Unknown, null, "resume", account, "--server", node.Url, "--state", _folder.FullName);

            StringAssert.Contains(output, "stays");
            Assert.IsFalse(output.Contains("Nothing was sent", StringComparison.Ordinal), output);
        }

        [TestMethod]
        public async Task TestUWallet_ARecordIsForOneProcess()
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            (string seed, string account) = NewAccount();
            PendingStore store = new(_folder.FullName, XahauNetwork.Testnet, account);
            using FileStream held = store.Lock();
            Assert.Throws<IOException>(() => store.Lock());

            string output = await ExampleProcess.RunAsync(
                "Wallet", seed, Exit.NotSent, null, "send", Receiver, "1", "--server", node.Url, "--state", _folder.FullName);

            StringAssert.Contains(output, "used by another process");
            Assert.AreEqual(0, node.Count("submit"));
        }

        /// <summary>Two programs that send with one key would replace each other's transactions.</summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUBot_DoesNotStartWhileTheWalletHasTheKey(bool install)
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            (string seed, string account) = NewAccount();
            using FileStream held = new PendingStore(_folder.FullName, XahauNetwork.Testnet, account).Lock();
            string[] command = install ? ["install", Hook()] : ["--hook", Receiver];

            string output = await ExampleProcess.RunAsync(
                "Bot", seed, 2, "yes", [.. command, "--server", node.Url, "--state", _folder.FullName]);

            StringAssert.Contains(output, "used by another process");
            Assert.AreEqual(0, node.Received.Count);
        }

        /// <summary>A lock that cannot be opened is not a lock that somebody has.</summary>
        [TestMethod]
        public void TestUWallet_ALockThatFailsNamesTheReason()
        {
            string path = Path.Combine(_folder.FullName, $"xahau-{XahauNetwork.Testnet.Id}-{Receiver}.lock");
            Directory.CreateDirectory(path);

            Exception error = Assert.Throws<Exception>(
                () => Cli.Lock(_folder.FullName, XahauNetwork.Testnet, Receiver));

            StringAssert.Contains(error.Message, path);
            Assert.IsFalse(error.Message.Contains("another process", StringComparison.Ordinal), error.Message);
        }

        /// <summary>What the program says when something fails that no command has handled.</summary>
        [TestMethod]
        [DataRow("send", true, Exit.Unknown)]
        [DataRow("send", false, Exit.NotSent)]
        [DataRow("resume", false, Exit.Unknown)]
        [DataRow("balance", false, Exit.NotSent)]
        [DataRow("faucet", false, Exit.NotSent)]
        public void TestUWallet_NothingWasSentIsSaidOnlyWhenItIsCertain(string command, bool began, int expected)
        {
            (string line, int code) = Exit.After(command, began, new IOException("The pipe is broken."));

            Assert.AreEqual(expected, code);
            Assert.AreEqual(expected == Exit.NotSent, line.Contains("Nothing was sent", StringComparison.Ordinal), line);
        }

        [TestMethod]
        public void TestUWallet_AFaucetThatWasAskedIsNotNothing()
        {
            foreach (Exception error in new Exception[] { new XahauFaucetException("late"), new OperationCanceledException() })
            {
                (string line, int code) = Exit.After("faucet", began: false, error);

                Assert.AreEqual(Exit.Unknown, code);
                Assert.IsFalse(line.Contains("Nothing was sent", StringComparison.Ordinal), line);
            }
        }

        /// <summary>The library gives the record, and the wallet has it on the disk before anything arrives.</summary>
        [TestMethod]
        [DataRow("testnet", 20u)]
        [DataRow("mainnet", 100u)]
        public async Task TestUWallet_TheRecordIsThereBeforeTheTransactionIsSent(string name, uint ledgers)
        {
            XahauNetwork network = name == "mainnet" ? XahauNetwork.Mainnet : XahauNetwork.Testnet;
            await using LedgerNode node = new(network);
            (string seed, string account) = NewAccount();
            PendingStore store = new(_folder.FullName, network, account);
            XahauPendingTransaction? stored = null;
            node.OnSubmit = (session, request) =>
            {
                stored = store.Read().Pending;
                return session.FailAsync(request, "invalidTransaction");
            };

            await ExampleProcess.RunAsync(
                "Wallet", seed, Exit.Unknown, "yes", "send", Receiver, "1", "--network", name, "--server", node.Url, "--state",
                _folder.FullName);

            Assert.IsNotNull(stored);
            Assert.AreEqual(node.Sent("submit")["tx_blob"]!.GetValue<string>(), stored.Blob);
            Assert.AreEqual(account, stored.Account);
            // The main network is asked about, and that takes time.
            Assert.AreEqual(LedgerNode.Before + 2 + ledgers, stored.LastLedgerSequence);
        }

        [TestMethod]
        public void TestUWallet_OnlyTheRecordOfTheSameTransactionIsChanged()
        {
            (PendingStore store, PendingRecord record) = Stored(Hash);

            Assert.IsFalse(store.Remove(OtherHash));
            Assert.ThrowsExactly<InvalidDataException>(
                () => store.Update(record.Pending with { Hash = OtherHash }));

            Assert.AreEqual(Hash, store.Read().Pending.Hash);
            Assert.IsTrue(store.Remove(Hash));
            Assert.IsFalse(store.Exists);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("{")]
        [DataRow("{}")]
        [DataRow("null")]
        public void TestUWallet_ADamagedRecordNamesTheFile(string content)
        {
            (PendingStore store, _) = Stored(Hash);
            File.WriteAllText(store.Path, content);

            InvalidDataException error = Assert.ThrowsExactly<InvalidDataException>(() => store.Read());

            StringAssert.Contains(error.Message, store.Path);
            StringAssert.Contains(error.Message, "history");
        }

        [TestMethod]
        public void TestUWallet_AWriteThatFailsLeavesNoDraft()
        {
            (PendingStore store, PendingRecord record) = Stored(Hash);

            Assert.ThrowsExactly<IOException>(() => store.Create(record));

            Assert.AreEqual(0, _folder.GetFiles("*.tmp").Length);
        }

        [TestMethod]
        public async Task TestUBot_InstallRefusesTheMainNetwork()
        {
            (string seed, _) = NewAccount();

            string output = await ExampleProcess.RunAsync("Bot", seed, 2, "yes", "install", Hook(), "--network", "mainnet");

            StringAssert.Contains(output, "not on the main network");
        }

        [TestMethod]
        public async Task TestUBot_InstallAsksBeforeItSetsTheHook()
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            node.OnSubmit = (session, request) => session.FailAsync(request, "invalidTransaction");
            (string seed, string account) = NewAccount();
            string[] install = ["install", Hook(), "--server", node.Url, "--state", _folder.FullName];

            string output = await ExampleProcess.RunAsync("Bot", seed, 2, "no", install);

            StringAssert.Contains(output, account);
            StringAssert.Contains(output, "refuses");
            Assert.AreEqual(0, node.Count("submit"));

            // The node refused it before it processed it, so this is no "may be installed".
            output = await ExampleProcess.RunAsync("Bot", seed, 2, "yes", install);

            JsonObject sent = XahauBinary.DecodeTransaction(node.Sent("submit")["tx_blob"]!.GetValue<string>(), out _)!;
            Assert.AreEqual("SetHook", sent["TransactionType"]!.GetValue<string>());
            Assert.IsFalse(output.Contains("stopped", StringComparison.Ordinal), output);
        }

        [TestMethod]
        public async Task TestUBot_ALedgerAheadOfTheChainIsAnError()
        {
            await using LedgerNode node = new(XahauNetwork.Testnet);
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "ledger_entry")
                    return false;
                await session.AnswerAsync(request, $"{{{LedgerNode.Source(LedgerNode.Before)}}}");
                return true;
            };
            (string seed, _) = NewAccount();

            string output = await ExampleProcess.RunAsync(
                "Bot", seed, 2, null, "--hook", Receiver, "--server", node.Url, "--state", _folder.FullName, "--from", "5000");

            StringAssert.Contains(output, "ahead of the chain");
        }

        [TestMethod]
        public void TestUExamples_TextOfStrangersCannotReorderOrBreakALine()
        {
            string printed = Cli.Printable("a\u202Eb\u2066c\u2028d\u2029e\u200Ff\ng");

            Assert.AreEqual("a\\u202eb\\u2066c\\u2028d\\u2029e\\u200ff\\u000ag", printed);
        }

        private static string Hook() => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Hooks", "state.wasm");

        private static (string Seed, string Address) NewAccount()
        {
            string seed = XrplKeypairs.GenerateSeed();
            using Xrpl.Core.LedgerKey key = Xrpl.Core.LedgerKey.FromSeed(seed);
            return (seed, key.DerivedAddress);
        }

        private string Folder(string name) => _folder.CreateSubdirectory(name).FullName;

        private (PendingStore Store, PendingRecord Record) Stored(string hash)
        {
            PendingStore store = new(_folder.FullName, XahauNetwork.Testnet, Receiver);
            PendingRecord record = new(
                new XahauPendingTransaction(hash, 21338, 120, 100, Hash) { Account = Receiver, Sequence = 7 }, "a test");
            store.Create(record);
            return (store, record);
        }
    }
}
