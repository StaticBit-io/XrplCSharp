using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The methods about accounts against the stand, one test for each.</summary>
    [TestClass]
    public class TestIXahauRpcAccounts
    {
        [TestMethod]
        public async Task TestIAccountInfo()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Accept);
            await SubmitAsync(account, "SignerListSet", new JsonObject
            {
                ["SignerQuorum"] = 1,
                ["SignerEntries"] = new JsonArray(new JsonObject
                {
                    ["SignerEntry"] = new JsonObject { ["Account"] = Genesis, ["SignerWeight"] = 1 },
                }),
            });
            await using XahauClient client = await ConnectAsync();

            AccountInfoResponse info = (await CallAsync<AccountInfoResponse>(client, new AccountInfoRequest
            {
                Account = account.Address,
                Ledger = XahauLedgerSpecifier.Validated,
                Hooks = true,
                SignerLists = true,
            })).Result;
            AccountInfoResponse first = (await CallAsync<AccountInfoResponse>(client, new AccountInfoRequest
            {
                Account = account.Address,
                SignerLists = true,
                ApiVersion = null,
            })).Result;
            AccountInfoResponse queued = (await CallAsync<AccountInfoResponse>(client, new AccountInfoRequest
            {
                Account = account.Address,
                Ledger = XahauLedgerSpecifier.Current,
                Queue = true,
            })).Result;

            Assert.AreEqual(account.Address, info.AccountData!.Account);
            Assert.AreEqual(true, info.Validated);
            Assert.AreEqual(64, info.Hooks!.First(hook => !hook.IsEmpty).HookHash!.Length);
            Assert.AreEqual(1u, info.AllSignerLists!.Single().SignerQuorum);
            Assert.IsNotNull(info.SignerLists);
            Assert.AreEqual(1u, first.AllSignerLists!.Single().SignerQuorum);
            Assert.IsNull(first.SignerLists, "version 1 puts the list inside the account");
            Assert.AreEqual(0u, queued.QueueData!.TxnCount);
            Assert.AreEqual(false, queued.Validated);
            Assert.IsNotNull(queued.LedgerCurrentIndex);
        }

        [TestMethod]
        public async Task TestIAccountLines()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();

            AccountLinesResponse page = (await CallAsync<AccountLinesResponse>(client, new AccountLinesRequest
            {
                Account = holder.Address,
                Peer = issuer.Address,
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            AccountLine line = page.Lines!.Single();
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "10"), line.BalanceAmount);
            Assert.AreEqual("100", line.Limit);
        }

        [TestMethod]
        public async Task TestIAccountObjects()
        {
            (_, TestAccount holder) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();

            AccountObjectsResponse page = (await CallAsync<AccountObjectsResponse>(client, new AccountObjectsRequest
            {
                Account = holder.Address,
                Ledger = XahauLedgerSpecifier.Validated,
                Type = nameof(XahauLedgerEntryType.RippleState),
            })).Result;

            Assert.IsInstanceOfType<RippleStateEntry>(page.AccountObjects!.Single());
            // For this filter the node compares its own names, with their case.
            AccountObjectsResponse blockers = (await CallAsync<AccountObjectsResponse>(client, new AccountObjectsRequest
            {
                Account = holder.Address,
                Ledger = XahauLedgerSpecifier.Validated,
                Type = nameof(XahauLedgerEntryType.RippleState),
                DeletionBlockersOnly = true,
            })).Result;
            Assert.IsInstanceOfType<RippleStateEntry>(blockers.AccountObjects!.Single());
        }

        [TestMethod]
        public async Task TestIAccountOffers()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            await SubmitAsync(holder, "OfferCreate", new JsonObject
            {
                ["TakerPays"] = "5000000",
                ["TakerGets"] = Issued("3", issuer),
            });
            await using XahauClient client = await ConnectAsync();

            AccountOffersResponse page = (await CallAsync<AccountOffersResponse>(client, new AccountOffersRequest
            {
                Account = holder.Address,
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            AccountOffer offer = page.Offers!.Single();
            Assert.AreEqual(XahauAmount.Native(5_000_000), offer.TakerPays);
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "3"), offer.TakerGets);
        }

        [TestMethod]
        public async Task TestIAccountTransactions()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            List<string> expected = new();
            for (int i = 0; i < 3; i++)
            {
                expected.Add(HashOf(await SubmitAsync(
                    accounts[0], "Payment", new JsonObject { ["Destination"] = accounts[1].Address, ["Amount"] = "1" })));
            }
            await using XahauClient client = await ConnectAsync();

            List<string> found = new();
            int pages = 0;
            await foreach (XahauResponse<AccountTransactionsResponse> page in client.RequestPages(
                new AccountTransactionsRequest { Account = accounts[0].Address, Limit = 2, Forward = true }))
            {
                AssertKnown(page);
                pages++;
                found.AddRange(page.Result.Transactions!.Select(transaction => transaction.Hash!));
            }
            AccountTransactionsResponse binary = (await CallAsync<AccountTransactionsResponse>(
                client, new AccountTransactionsRequest { Account = accounts[0].Address, Binary = true })).Result;

            Assert.IsTrue(pages > 1);
            // The first one funded the account.
            CollectionAssert.AreEqual(expected, found.Skip(1).ToList());
            CollectionAssert.AreEquivalent(found, binary.Transactions!.Select(transaction => transaction.Hash!).ToList());
            Assert.IsFalse(binary.Transactions!.Any(transaction => transaction is XahauTransactionUnknown));
        }

        [TestMethod]
        public async Task TestIAccountChannels()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            string channel = await OpenChannelAsync(accounts[0], accounts[1]);
            await using XahauClient client = await ConnectAsync();

            AccountChannelsResponse page = (await CallAsync<AccountChannelsResponse>(client, new AccountChannelsRequest
            {
                Account = accounts[0].Address,
                DestinationAccount = accounts[1].Address,
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            AccountChannel found = page.Channels!.Single();
            Assert.AreEqual(channel, found.ChannelId);
            Assert.AreEqual(XahauAmount.Native(1_000_000), found.Amount);
            Assert.AreEqual(XahauAmount.Native(0), found.BalanceAmount);
        }

        [TestMethod]
        public async Task TestIAccountCurrencies()
        {
            (_, TestAccount holder) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();

            AccountCurrenciesResponse currencies = (await CallAsync<AccountCurrenciesResponse>(
                client, new AccountCurrenciesRequest { Account = holder.Address, Ledger = XahauLedgerSpecifier.Validated })).Result;

            CollectionAssert.AreEqual(new[] { "USD" }, currencies.SendCurrencies!.ToArray());
            CollectionAssert.AreEqual(new[] { "USD" }, currencies.ReceiveCurrencies!.ToArray());
        }

        [TestMethod]
        public async Task TestIGatewayBalances()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();

            GatewayBalancesResponse owed = (await CallAsync<GatewayBalancesResponse>(
                client, new GatewayBalancesRequest { Account = issuer.Address, Ledger = XahauLedgerSpecifier.Validated })).Result;
            GatewayBalancesResponse hot = (await CallAsync<GatewayBalancesResponse>(client, new GatewayBalancesRequest
            {
                Account = issuer.Address,
                HotWallets = new[] { holder.Address },
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            Assert.AreEqual("10", owed.Obligations!["USD"]);
            Assert.IsNull(hot.Obligations);
            Assert.AreEqual(
                XahauAmount.Issued("USD", issuer.Address, "10"),
                hot.Balances![holder.Address].Single().ToAmount(issuer.Address));
        }

        [TestMethod]
        public async Task TestINoRippleCheck()
        {
            (TestAccount issuer, _) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();

            NoRippleCheckResponse check = (await CallAsync<NoRippleCheckResponse>(client, new NoRippleCheckRequest
            {
                Account = issuer.Address,
                Role = "gateway",
                Transactions = true,
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            Assert.IsTrue(check.Problems!.Count > 0);
            Assert.AreEqual("AccountSet", check.Transactions![0].GetProperty("TransactionType").GetString());
        }

        [TestMethod]
        public async Task TestIDepositAuthorized()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await using XahauClient client = await ConnectAsync();
            DepositAuthorizedRequest request = new()
            {
                SourceAccount = accounts[0].Address,
                DestinationAccount = accounts[1].Address,
                Ledger = XahauLedgerSpecifier.Validated,
            };

            DepositAuthorizedResponse open = (await CallAsync<DepositAuthorizedResponse>(client, request)).Result;
            // asfDepositAuth
            await SubmitAsync(accounts[1], "AccountSet", new JsonObject { ["SetFlag"] = 9 });
            DepositAuthorizedResponse closed = (await CallAsync<DepositAuthorizedResponse>(client, request)).Result;

            Assert.AreEqual(true, open.IsDepositAuthorized);
            Assert.AreEqual(false, closed.IsDepositAuthorized);
        }
    }
}
