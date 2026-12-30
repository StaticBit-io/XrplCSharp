using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The methods about transactions and ledgers against the stand, one test for each.</summary>
    [TestClass]
    public class TestIXahauRpcLedger
    {
        [TestMethod]
        public async Task TestITx()
        {
            (string hash, string destination) = await PaymentAsync();
            await using XahauClient client = await ConnectAsync();

            XahauTransactionResponse byHash = (await CallAsync<XahauTransactionResponse>(client, new TxRequest { Transaction = hash })).Result;
            XahauTransactionResponse byCtid = (await CallAsync<XahauTransactionResponse>(client, new TxRequest { Ctid = byHash.Ctid })).Result;
            XahauTransactionResponse binary = (await CallAsync<XahauTransactionResponse>(
                client, new TxRequest { Transaction = hash, Binary = true })).Result;
            XahauTransactionResponse first = (await CallAsync<XahauTransactionResponse>(
                client, new TxRequest { Transaction = hash, ApiVersion = null })).Result;
            uint ledger = byHash.LedgerIndex!.Value;
            XahauNodeException missing = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => client.Request<XahauTransactionResponse>(new TxRequest
                {
                    Transaction = new string('1', 64),
                    MinLedger = ledger,
                    MaxLedger = ledger,
                }).WaitAsync(Limit));

            foreach (XahauTransactionResponse transaction in new[] { byHash, byCtid, binary, first })
            {
                Assert.AreEqual(destination, ((PaymentResponse)transaction).Destination);
                Assert.AreEqual(hash, transaction.Hash);
                Assert.AreEqual("tesSUCCESS", transaction.Result);
                Assert.AreEqual(true, transaction.Validated);
            }
            Assert.AreEqual("txnNotFound", missing.Error);
            Assert.AreEqual(true, missing.SearchedAll());
        }

        [TestMethod]
        public async Task TestITransactionEntry()
        {
            (string hash, string destination) = await PaymentAsync();
            await using XahauClient client = await ConnectAsync();
            uint ledger = (await CallAsync<XahauTransactionResponse>(client, new TxRequest { Transaction = hash })).Result.LedgerIndex!.Value;

            XahauTransactionResponse entry = (await CallAsync<XahauTransactionResponse>(
                client, new TransactionEntryRequest { TxHash = hash, Ledger = XahauLedgerSpecifier.Index(ledger) })).Result;

            Assert.AreEqual(destination, ((PaymentResponse)entry).Destination);
            Assert.AreEqual(ledger, entry.LedgerIndex);
            Assert.AreEqual("tesSUCCESS", entry.Result);
        }

        [TestMethod]
        public async Task TestILedger()
        {
            (string hash, _) = await PaymentAsync();
            await using XahauClient client = await ConnectAsync();
            uint index = (await CallAsync<XahauTransactionResponse>(client, new TxRequest { Transaction = hash })).Result.LedgerIndex!.Value;
            XahauLedgerSpecifier ledger = XahauLedgerSpecifier.Index(index);

            LedgerResponse hashes = (await CallAsync<LedgerResponse>(client, new LedgerRequest { Ledger = ledger, Transactions = true })).Result;
            LedgerResponse full = (await CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = ledger, Transactions = true, Expand = true })).Result;
            LedgerResponse binary = (await CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = ledger, Transactions = true, Expand = true, Binary = true })).Result;
            LedgerResponse first = (await CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = ledger, Transactions = true, Expand = true, ApiVersion = null })).Result;
            LedgerResponse unnamed = (await CallAsync<LedgerResponse>(client, new LedgerRequest())).Result;
            LedgerResponse queue = (await CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = XahauLedgerSpecifier.Current, Queue = true })).Result;

            Assert.IsTrue(hashes.Ledger!.Transactions!.Any(transaction => transaction.Hash == hash));
            foreach (LedgerResponse response in new[] { full, binary, first })
            {
                Assert.AreEqual(index, response.Ledger!.LedgerIndex ?? response.LedgerIndex);
                XahauTransactionResponse payment = response.Ledger.Transactions!.Single(transaction => transaction.Hash == hash);
                Assert.IsInstanceOfType<PaymentResponse>(payment);
                Assert.AreEqual("tesSUCCESS", payment.Result);
            }
            Assert.IsNotNull(unnamed.Closed!.Ledger!.LedgerHash);
            Assert.AreEqual(false, unnamed.Open!.Ledger!.Closed);
            Assert.AreEqual(false, queue.Validated);
        }

        [TestMethod]
        public async Task TestILedgerClosed()
        {
            await PaymentAsync();
            await using XahauClient client = await ConnectAsync();

            LedgerClosedResponse closed = (await CallAsync<LedgerClosedResponse>(client, new LedgerClosedRequest())).Result;

            Assert.AreEqual(64, closed.LedgerHash!.Length);
            Assert.IsTrue(closed.LedgerIndex > 2);
        }

        [TestMethod]
        public async Task TestILedgerCurrent()
        {
            await PaymentAsync();
            await using XahauClient client = await ConnectAsync();

            LedgerCurrentResponse current = (await CallAsync<LedgerCurrentResponse>(client, new LedgerCurrentRequest())).Result;

            Assert.IsTrue(current.LedgerCurrentIndex > 3);
        }

        [TestMethod]
        public async Task TestILedgerData()
        {
            await PaymentAsync();
            await using XahauClient client = await ConnectAsync();

            HashSet<string> accounts = new();
            await foreach (XahauResponse<LedgerDataResponse> page in client.RequestPages(
                new LedgerDataRequest { Type = "account", Limit = 16 }))
            {
                AssertKnown(page);
                Assert.AreEqual(true, page.Result.Validated);
                accounts.UnionWith(page.Result.State!.Cast<AccountRootEntry>().Select(root => root.Account!));
            }
            LedgerDataResponse binary = (await CallAsync<LedgerDataResponse>(
                client, new LedgerDataRequest { Ledger = XahauLedgerSpecifier.Validated, Binary = true })).Result;

            Assert.IsTrue(accounts.Contains(Genesis));
            Assert.IsTrue(binary.State!.Count > 0);
            Assert.IsFalse(binary.State.Any(entry => entry is XahauLedgerEntryUnknown));
        }

        [TestMethod]
        public async Task TestILedgerEntry()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            TestAccount hooked = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(hooked.Address, hooked.Secret, HookFixture.State);
            byte[] key = "k"u8.ToArray();
            await SubmitAsync(holder, "Payment", new JsonObject
            {
                ["Destination"] = hooked.Address,
                ["Amount"] = "1",
                ["HookParameters"] = HookFixtures.StateKey(key),
            });
            uint offer = SequenceOf(await SubmitAsync(
                holder, "OfferCreate", new JsonObject { ["TakerPays"] = "5000000", ["TakerGets"] = Issued("1", issuer) }));
            uint check = SequenceOf(await SubmitAsync(
                holder, "CheckCreate", new JsonObject { ["Destination"] = issuer.Address, ["SendMax"] = "10" }));
            uint escrow = SequenceOf(await SubmitAsync(holder, "EscrowCreate", new JsonObject
            {
                ["Destination"] = issuer.Address,
                ["Amount"] = "10",
                ["FinishAfter"] = LedgerNow + 3600,
            }));
            JsonNode tickets = await SubmitAsync(holder, "TicketCreate", new JsonObject { ["TicketCount"] = 1 });
            await SubmitAsync(holder, "DepositPreauth", new JsonObject { ["Authorize"] = issuer.Address });
            string channel = await OpenChannelAsync(holder, issuer);
            string uri = $"ipfs://stand/{holder.Address}";
            await SubmitAsync(holder, "URITokenMint", new JsonObject { ["URI"] = Hex(uri) });
            uint start = (uint)LedgerNow + 3600;
            await SubmitAsync(holder, "CronSet", new JsonObject
            {
                ["StartTime"] = start,
                ["RepeatCount"] = 1,
                ["DelaySeconds"] = 86400,
            });
            await SubmitAsync(holder, "OracleSet", OracleFields());
            string stateKey = new string('0', 62) + "6B";
            await using XahauClient client = await ConnectAsync();

            XahauLedgerEntry root = await FoundAsync(client, XahauLedgerEntrySelector.AccountRoot(holder.Address));
            XahauLedgerEntry hook = await FoundAsync(client, XahauLedgerEntrySelector.Hook(hooked.Address));
            string hookHash = ((HookEntry)hook).Hooks![0].HookHash!;
            Assert.IsInstanceOfType<HookDefinitionEntry>(await FoundAsync(client, XahauLedgerEntrySelector.HookDefinition(hookHash)));
            XahauLedgerEntry token = await FoundAsync(client, XahauLedgerEntrySelector.UriToken(holder.Address, uri));
            (XahauLedgerEntrySelector Selector, Type Type)[] present =
            {
                (XahauLedgerEntrySelector.Index(root.Index!), typeof(AccountRootEntry)),
                (XahauLedgerEntrySelector.RippleState(holder.Address, issuer.Address, "USD"), typeof(RippleStateEntry)),
                (XahauLedgerEntrySelector.HookState(hooked.Address, stateKey, HookFixtures.Namespace), typeof(HookStateEntry)),
                (XahauLedgerEntrySelector.Offer(holder.Address, offer), typeof(OfferEntry)),
                (XahauLedgerEntrySelector.Check(LedgerIds.Check(holder.Address, check)), typeof(CheckEntry)),
                (XahauLedgerEntrySelector.Escrow(holder.Address, escrow), typeof(EscrowEntry)),
                (XahauLedgerEntrySelector.PayChannel(channel), typeof(PayChannelEntry)),
                (XahauLedgerEntrySelector.Ticket(holder.Address, SequenceOf(tickets) + 1), typeof(TicketEntry)),
                (XahauLedgerEntrySelector.DepositPreauth(holder.Address, issuer.Address), typeof(DepositPreauthEntry)),
                (XahauLedgerEntrySelector.OwnerDirectory(holder.Address), typeof(DirectoryNodeEntry)),
                (XahauLedgerEntrySelector.UriTokenById(token.Index!), typeof(URITokenEntry)),
                (XahauLedgerEntrySelector.Cron(holder.Address, start), typeof(CronEntry)),
                (XahauLedgerEntrySelector.Oracle(holder.Address, 1), typeof(OracleEntry)),
                (XahauLedgerEntrySelector.Amendments(), typeof(AmendmentsEntry)),
                (XahauLedgerEntrySelector.FeeSettings(), typeof(FeeSettingsEntry)),
            };
            foreach ((XahauLedgerEntrySelector selector, Type type) in present)
                Assert.IsInstanceOfType(await FoundAsync(client, selector), type, selector.Name);

            // The stand has none of these, and saying so shows that the node understood the selector.
            const string Key = "ED02E3102D348B688CCDAF2D40FA9549E7C25EE926A15880E40D5BB0E2168A14DE";
            XahauLedgerEntrySelector[] absent =
            {
                XahauLedgerEntrySelector.EmittedTransaction(new string('2', 64)),
                XahauLedgerEntrySelector.ImportVlSequence(Key),
                XahauLedgerEntrySelector.Manifest(Key),
                XahauLedgerEntrySelector.AppLoader(holder.Address),
                XahauLedgerEntrySelector.UnlReport(),
                XahauLedgerEntrySelector.NegativeUnl(),
                XahauLedgerEntrySelector.Directory(new string('3', 64)),
            };
            foreach (XahauLedgerEntrySelector selector in absent)
            {
                XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                    () => FoundAsync(client, selector), selector.Name);
                Assert.AreEqual("entryNotFound", error.Error, selector.Name);
            }

            LedgerEntryResponse binary = (await CallAsync<LedgerEntryResponse>(client, new LedgerEntryRequest
            {
                Selector = XahauLedgerEntrySelector.AccountRoot(holder.Address),
                Ledger = XahauLedgerSpecifier.Validated,
                Binary = true,
            })).Result;
            Assert.AreEqual(holder.Address, ((AccountRootEntry)binary.Entry!).Account);
        }

        internal static JsonObject OracleFields() => new()
        {
            ["OracleDocumentID"] = 1,
            ["Provider"] = Hex("stand"),
            ["AssetClass"] = Hex("currency"),
            ["LastUpdateTime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["PriceDataSeries"] = new JsonArray(new JsonObject
            {
                ["PriceData"] = new JsonObject
                {
                    ["BaseAsset"] = "XAH",
                    ["QuoteAsset"] = "USD",
                    // 740 with one decimal place.
                    ["AssetPrice"] = "2E4",
                    ["Scale"] = 1,
                },
            }),
        };

        private static async Task<XahauLedgerEntry> FoundAsync(XahauClient client, XahauLedgerEntrySelector selector)
            => (await CallAsync<LedgerEntryResponse>(
                client, new LedgerEntryRequest { Selector = selector, Ledger = XahauLedgerSpecifier.Validated })).Result.Entry!;

        private static async Task<(string Hash, string Destination)> PaymentAsync()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            JsonNode paid = await SubmitAsync(
                accounts[0], "Payment", new JsonObject { ["Destination"] = accounts[1].Address, ["Amount"] = "1" });
            return (HashOf(paid), accounts[1].Address);
        }
    }
}
