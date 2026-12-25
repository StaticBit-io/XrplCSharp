using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;

using Xrpl.Tests;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The methods about hooks, order books and paths against the stand, one test for each.</summary>
    [TestClass]
    public class TestIXahauRpcHooksBooks
    {
        private const int Entries = 300;

        [TestMethod]
        public async Task TestIAccountNamespace()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(100_000_000), XahauStand.FundAsync(200_000_000));
            (TestAccount sender, TestAccount hooked) = (accounts[0], accounts[1]);
            await HookFixtures.InstallAsync(hooked.Address, hooked.Secret, HookFixture.State);
            await WriteStateAsync(sender, hooked);
            await using XahauClient client = await ConnectAsync();

            Dictionary<int, byte[]> found = new();
            int pages = 0;
            await foreach (XahauResponse<AccountNamespaceResponse> page in client.RequestPages(
                new AccountNamespaceRequest { Account = hooked.Address, NamespaceId = HookFixtures.Namespace, Limit = 70 }))
            {
                AssertKnown(page);
                pages++;
                Assert.IsFalse(page.Result.MarkerNotFound);
                foreach (HookStateEntry entry in page.Result.Entries!.Cast<HookStateEntry>())
                {
                    // The key is the number of the payment, padded on the left; the data are its bytes.
                    int number = (entry.Key![30] << 8) | entry.Key[31];
                    found.Add(number, entry.Data!);
                }
            }

            Assert.AreEqual(5, pages);
            CollectionAssert.AreEquivalent(Enumerable.Range(1, Entries).ToArray(), found.Keys);
            CollectionAssert.AreEqual(Key(Entries), found[Entries]);

            XahauNodeException missing = await Assert.ThrowsExactlyAsync<XahauNodeException>(() =>
                client.Request<AccountNamespaceResponse>(new AccountNamespaceRequest
                {
                    Account = hooked.Address,
                    NamespaceId = new string('0', 64),
                }).WaitAsync(Limit));
            Assert.AreEqual("namespaceNotFound", missing.Error);
        }

        [TestMethod]
        public async Task TestISimulate()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount sender, TestAccount hooked) = (accounts[0], accounts[1]);
            await HookFixtures.InstallAsync(hooked.Address, hooked.Secret, HookFixture.Reject);
            string before = (await XahauStand.AccountAsync(sender.Address)).ToJsonString();
            await using XahauClient client = await ConnectAsync();
            JsonObject payment = new()
            {
                ["TransactionType"] = "Payment",
                ["Account"] = sender.Address,
                ["Destination"] = hooked.Address,
                ["Amount"] = "1",
            };

            SimulateResponse forecast =
                (await CallAsync<SimulateResponse>(client, new SimulateRequest { TxJson = payment })).Result;
            SimulateResponse binary = (await CallAsync<SimulateResponse>(client, new SimulateRequest
            {
                TxBlob = Utils.XahauBinary.Encode(forecast.TxJson!),
                Binary = true,
            })).Result;

            foreach (SimulateResponse response in new[] { forecast, binary })
            {
                Assert.AreEqual("tecHOOK_REJECTED", response.EngineResult);
                Assert.AreEqual(false, response.Applied);
                Assert.IsNull(response.Meta!.DecodeError);
                Assert.AreEqual("refused by test hook", response.Meta.HookExecutions!.Single().ReturnText);
                Assert.AreEqual(hooked.Address, response.Meta.HookExecutions!.Single().HookAccount);
                Assert.AreEqual(sender.Address, response.Transaction!.Account);
            }
            // The node filled the transaction in: the fee is that of the payment with its hook.
            Assert.IsTrue(forecast.TxJson!.Fee!.TryGetDrops(out long fee) && fee > 10, forecast.TxJson.Fee.Value);
            Assert.AreEqual(21337u, forecast.TxJson.NetworkId);
            Assert.AreEqual(before, (await XahauStand.AccountAsync(sender.Address)).ToJsonString(), "nothing was applied");
        }

        [TestMethod]
        public async Task TestIHookValidateRpc()
        {
            await using XahauClient client = await ConnectAsync();

            HookValidateResponse good = (await CallAsync<HookValidateResponse>(
                client, new HookValidateRequest { Code = Convert.ToHexString(HookFixture.Accept.Code) })).Result;
            // A module with nothing in it: no hook function.
            HookValidateResponse bad = (await CallAsync<HookValidateResponse>(
                client, new HookValidateRequest { Code = "0061736D01000000" })).Result;

            Assert.AreEqual(true, good.Valid);
            Assert.IsTrue(good.InstructionCountHook > 0);
            Assert.AreEqual(false, bad.Valid);
            Assert.IsNull(bad.InstructionCountHook);
            Assert.IsTrue(bad.Log!.Count > 0);
        }

        [TestMethod]
        public async Task TestIRandom()
        {
            await using XahauClient client = await ConnectAsync();

            string first = (await CallAsync<RandomResponse>(client, new RandomRequest())).Result.Random!;
            string second = (await CallAsync<RandomResponse>(client, new RandomRequest())).Result.Random!;

            Assert.AreEqual(64, first.Length);
            Assert.AreNotEqual(first, second);
        }

        [TestMethod]
        public async Task TestIPwaValidate()
        {
            TestAccount account = await XahauStand.FundAsync(10_000_000);
            await using XahauClient client = await ConnectAsync();

            PwaValidateResponse response = (await CallAsync<PwaValidateResponse>(client, new PwaValidateRequest
            {
                Account = account.Address,
                Hash = new string('1', 64),
                Domain = "example.com",
            })).Result;

            Assert.AreEqual(false, response.Valid);
            Assert.AreEqual("no loader", response.Reason);
            Assert.IsNotNull(response.LedgerIndex);
        }

        [TestMethod]
        public async Task TestIBookOffers()
        {
            TestAccount[] accounts = await Task.WhenAll(
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount issuer, TestAccount partly, TestAccount unfunded) = (accounts[0], accounts[1], accounts[2]);
            foreach (TestAccount holder in new[] { partly, unfunded })
            {
                await SubmitAsync(holder, "TrustSet", new JsonObject { ["LimitAmount"] = Issued("100", issuer) });
                await SubmitAsync(issuer, "Payment", new JsonObject
                {
                    ["Destination"] = holder.Address,
                    ["Amount"] = Issued("4", issuer),
                });
                // 10 USD for 10 XAH, of which only 4 USD are there.
                await SubmitAsync(holder, "OfferCreate", new JsonObject
                {
                    ["TakerPays"] = "10000000",
                    ["TakerGets"] = Issued("10", issuer),
                });
            }
            // The second one gives its tokens back and keeps the offer.
            await SubmitAsync(unfunded, "Payment", new JsonObject
            {
                ["Destination"] = issuer.Address,
                ["Amount"] = Issued("4", issuer),
            });
            await using XahauClient client = await ConnectAsync();

            BookOffersResponse book = (await CallAsync<BookOffersResponse>(client, new BookOffersRequest
            {
                TakerPays = XahauIssue.Native,
                TakerGets = XahauIssue.Issued("USD", issuer.Address),
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            BookOffer first = book.Offers!.Single(offer => offer.Account == partly.Address);
            Assert.AreEqual(XahauAmount.Native(10_000_000), first.TakerPays);
            Assert.AreEqual(XahauAmount.Native(4_000_000), first.FundedTakerPays);
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "4"), first.FundedTakerGets);
            Assert.AreEqual("4", first.OwnerFunds);
            Assert.AreEqual(false, first.IsUnfunded);
            BookOffer second = book.Offers!.Single(offer => offer.Account == unfunded.Address);
            Assert.AreEqual(XahauAmount.Native(0), second.FundedTakerPays);
            Assert.AreEqual(true, second.IsUnfunded);
        }

        [TestMethod]
        public async Task TestIBookOffers_OneOwnerAndATransferRate()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount issuer, TestAccount owner) = (accounts[0], accounts[1]);
            // A quarter on top of what goes from one holder to another.
            await SubmitAsync(issuer, "AccountSet", new JsonObject { ["TransferRate"] = 1_250_000_000 });
            await SubmitAsync(owner, "TrustSet", new JsonObject { ["LimitAmount"] = Issued("100", issuer) });
            await SubmitAsync(issuer, "Payment", new JsonObject
            {
                ["Destination"] = owner.Address,
                ["Amount"] = Issued("10", issuer),
            });
            foreach ((string pays, string gets) in new[] { ("4000000", "4"), ("20000000", "10") })
            {
                await SubmitAsync(owner, "OfferCreate", new JsonObject
                {
                    ["TakerPays"] = pays,
                    ["TakerGets"] = Issued(gets, issuer),
                });
            }
            await using XahauClient client = await ConnectAsync();
            BookOffersRequest request = new()
            {
                TakerPays = XahauIssue.Native,
                TakerGets = XahauIssue.Issued("USD", issuer.Address),
                Ledger = XahauLedgerSpecifier.Validated,
            };

            IReadOnlyList<BookOffer> offers = (await CallAsync<BookOffersResponse>(client, request)).Result.Offers!;
            request.Taker = issuer.Address;
            IReadOnlyList<BookOffer> forIssuer = (await CallAsync<BookOffersResponse>(client, request)).Result.Offers!;

            // The first offer takes 4 of the 10 and 1 more for the fee, which leaves 5 for the second: 4 and its fee.
            Assert.AreEqual("10", offers[0].OwnerFunds);
            Assert.IsNull(offers[0].TakerGetsFunded);
            Assert.IsNull(offers[1].OwnerFunds);
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "4"), offers[1].FundedTakerGets);
            Assert.AreEqual(XahauAmount.Native(8_000_000), offers[1].FundedTakerPays);
            // The issuer pays no fee to itself.
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "6"), forIssuer[1].FundedTakerGets);
            Assert.AreEqual(XahauAmount.Native(12_000_000), forIssuer[1].FundedTakerPays);
        }

        [TestMethod]
        public async Task TestIBookChanges()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            TestAccount taker = await XahauStand.FundAsync(50_000_000);
            await SubmitAsync(holder, "OfferCreate", new JsonObject
            {
                ["TakerPays"] = "5000000",
                ["TakerGets"] = Issued("5", issuer),
            });
            JsonNode taken = await SubmitAsync(taker, "OfferCreate", new JsonObject
            {
                ["TakerPays"] = Issued("2", issuer),
                ["TakerGets"] = "2000000",
            });
            await using XahauClient client = await ConnectAsync();

            BookChangesResponse changes = (await CallAsync<BookChangesResponse>(client, new BookChangesRequest
            {
                Ledger = XahauLedgerSpecifier.Index((await XahauStand.CallAsync(
                    "tx", new JsonObject { ["transaction"] = HashOf(taken) }))["ledger_index"]!.GetValue<uint>()),
            })).Result;

            BookChange change = changes.Changes!.Single(entry => entry.AmountB?.Issuer == issuer.Address);
            Assert.AreEqual(XahauAmount.Native(2_000_000), change.AmountA);
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "2"), change.AmountB);
            Assert.AreEqual("1000000", change.Close);
        }

        [TestMethod]
        public async Task TestIRipplePathFind()
        {
            (TestAccount sender, TestAccount receiver, TestAccount issuer) = await MarketAsync();
            await using XahauClient client = await ConnectAsync();

            RipplePathFindResponse found = (await CallAsync<RipplePathFindResponse>(client, new RipplePathFindRequest
            {
                SourceAccount = sender.Address,
                DestinationAccount = receiver.Address,
                DestinationAmount = XahauAmount.Issued("USD", issuer.Address, "2"),
                SourceCurrencies = new[] { new XahauSourceCurrency("XAH") },
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            Assert.AreEqual(XahauAmount.Native(2_000_000), found.Alternatives!.Single().SourceAmount);
            Assert.IsTrue(found.DestinationCurrencies!.Contains("USD"));
            Assert.AreEqual(true, found.Validated);
        }

        [TestMethod]
        public async Task TestIPathFind()
        {
            (TestAccount sender, TestAccount receiver, TestAccount issuer) = await MarketAsync();
            await using XahauClient client = await ConnectAsync();
            Observed<XahauPathFindUpdate> updates = new();
            client.OnPathFind += update =>
            {
                updates.Add(update);
                return Task.CompletedTask;
            };

            PathFindResponse created = (await CallAsync<PathFindResponse>(client, new PathFindCreateRequest
            {
                SourceAccount = sender.Address,
                DestinationAccount = receiver.Address,
                DestinationAmount = XahauAmount.Issued("USD", issuer.Address, "2"),
                SourceCurrencies = new[] { new XahauSourceCurrency("XAH") },
            })).Result;
            XahauPathFindUpdate update = await updates.WaitAsync(message => message.FullReply == true);
            PathFindResponse status = (await CallAsync<PathFindResponse>(client, new PathFindStatusRequest())).Result;
            PathFindResponse closed = (await CallAsync<PathFindResponse>(client, new PathFindCloseRequest())).Result;

            Assert.AreEqual(sender.Address, created.SourceAccount);
            Assert.AreEqual(XahauAmount.Native(2_000_000), created.Alternatives!.Single().SourceAmount);
            Assert.AreEqual(created.Id!.Value.GetString(), update.Id!.Value.GetString());
            Assert.AreEqual(XahauAmount.Native(2_000_000), update.Alternatives!.Single().SourceAmount);
            Assert.AreEqual(receiver.Address, status.DestinationAccount);
            Assert.AreEqual("success", status.Status);
            Assert.AreEqual(true, closed.Closed);
            XahauNodeException gone = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => client.Request<PathFindResponse>(new PathFindStatusRequest()).WaitAsync(Limit));
            Assert.AreEqual("noPathRequest", gone.Error);
        }

        /// <summary>A sender with XAH, a receiver with a line for USD, and an offer that sells USD for XAH one for one.</summary>
        private static async Task<(TestAccount Sender, TestAccount Receiver, TestAccount Issuer)> MarketAsync()
        {
            TestAccount[] accounts = await Task.WhenAll(
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000),
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount issuer, TestAccount maker) = (accounts[2], accounts[3]);
            // DefaultRipple, before any line: without it a payment cannot go from an order book on to the receiver.
            await SubmitAsync(issuer, "AccountSet", new JsonObject { ["SetFlag"] = 8 });
            await SubmitAsync(maker, "TrustSet", new JsonObject { ["LimitAmount"] = Issued("100", issuer) });
            await SubmitAsync(issuer, "Payment", new JsonObject
            {
                ["Destination"] = maker.Address,
                ["Amount"] = Issued("10", issuer),
            });
            await SubmitAsync(accounts[1], "TrustSet", new JsonObject { ["LimitAmount"] = Issued("100", issuer) });
            await SubmitAsync(maker, "OfferCreate", new JsonObject
            {
                ["TakerPays"] = "5000000",
                ["TakerGets"] = Issued("5", issuer),
            });
            return (accounts[0], accounts[1], issuer);
        }

        private static byte[] Key(int number) => new[] { (byte)(number >> 8), (byte)number };

        /// <summary>
        /// One payment for each entry, sent one after another with their own sequence numbers, so that they share ledgers
        /// instead of waiting for one each.
        /// </summary>
        internal static async Task WriteStateAsync(TestAccount sender, TestAccount hooked)
        {
            uint sequence = (await XahauStand.AccountAsync(sender.Address))["Sequence"]!.GetValue<uint>();
            string last = "";
            for (int number = 1; number <= Entries; number++)
            {
                JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject
                {
                    ["secret"] = sender.Secret,
                    ["tx_json"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = sender.Address,
                        ["Destination"] = hooked.Address,
                        ["Amount"] = "1",
                        ["Sequence"] = sequence++,
                        ["HookParameters"] = HookFixtures.StateKey(Key(number)),
                    },
                });
                Assert.AreEqual("tesSUCCESS", answer["engine_result"]?.GetValue<string>(), answer.ToJsonString());
                last = answer["tx_json"]!["hash"]!.GetValue<string>();
            }

            DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
            while ((await XahauStand.CallAsync("tx", new JsonObject { ["transaction"] = last }))["validated"]
                ?.GetValue<bool>() != true)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "the last payment was not validated in time");
                await Task.Delay(500);
            }
        }
    }
}
