using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

using Xrpl.AddressCodec;

namespace Xahau.Tests
{
    /// <summary>
    /// The responses read what the public nodes of Xahau sent on 2026-12-24, recorded over WebSocket in
    /// <c>Fixtures/Responses/rpc</c>. Strict mode has to know every member.
    /// </summary>
    [TestClass]
    public class TestUXahauRpcModels
    {
        private const string Genesis = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        [DataRow("account_info.json", typeof(AccountInfoResponse))]
        [DataRow("account_lines.json", typeof(AccountLinesResponse))]
        [DataRow("account_objects.json", typeof(AccountObjectsResponse))]
        [DataRow("account_offers.json", typeof(AccountOffersResponse))]
        [DataRow("account_tx.json", typeof(AccountTransactionsResponse))]
        [DataRow("account_tx_v1.json", typeof(AccountTransactionsResponse))]
        [DataRow("account_tx_binary.json", typeof(AccountTransactionsResponse))]
        [DataRow("account_currencies.json", typeof(AccountCurrenciesResponse))]
        [DataRow("account_channels.json", typeof(AccountChannelsResponse))]
        [DataRow("gateway_balances.json", typeof(GatewayBalancesResponse))]
        [DataRow("noripple_check.json", typeof(NoRippleCheckResponse))]
        [DataRow("deposit_authorized.json", typeof(DepositAuthorizedResponse))]
        [DataRow("tx.json", typeof(XahauTransactionResponse))]
        [DataRow("tx_v1.json", typeof(XahauTransactionResponse))]
        [DataRow("tx_binary.json", typeof(XahauTransactionResponse))]
        [DataRow("transaction_entry.json", typeof(XahauTransactionResponse))]
        [DataRow("ledger.json", typeof(LedgerResponse))]
        [DataRow("ledger_hashes.json", typeof(LedgerResponse))]
        [DataRow("ledger_binary.json", typeof(LedgerResponse))]
        [DataRow("ledger_no_argument.json", typeof(LedgerResponse))]
        [DataRow("ledger_closed.json", typeof(LedgerClosedResponse))]
        [DataRow("ledger_current.json", typeof(LedgerCurrentResponse))]
        [DataRow("ledger_data.json", typeof(LedgerDataResponse))]
        [DataRow("ledger_data_binary.json", typeof(LedgerDataResponse))]
        [DataRow("ledger_entry.json", typeof(LedgerEntryResponse))]
        [DataRow("ledger_entry_binary.json", typeof(LedgerEntryResponse))]
        [DataRow("ledger_entry_unl_report.json", typeof(LedgerEntryResponse))]
        [DataRow("server_info.json", typeof(ServerInfoResponse))]
        [DataRow("server_info_testnet.json", typeof(ServerInfoResponse))]
        [DataRow("server_state.json", typeof(ServerStateResponse))]
        [DataRow("server_state_testnet.json", typeof(ServerStateResponse))]
        [DataRow("server_definitions.json", typeof(ServerDefinitionsResponse))]
        [DataRow("fee.json", typeof(FeeResponse))]
        [DataRow("feature.json", typeof(ServerFeaturesResponse))]
        [DataRow("feature_all.json", typeof(ServerFeaturesResponse))]
        [DataRow("ping.json", typeof(PingResponse))]
        [DataRow("version.json", typeof(VersionResponse))]
        [DataRow("version_1.json", typeof(VersionResponse))]
        public void TestUStrictMode_KnowsEveryMember(string fixture, Type type)
        {
            List<string> unknown = new();

            object? response = JsonSerializer.Deserialize(Text(fixture), type, XahauJsonOptions.CreateStrict(unknown));

            Assert.IsNotNull(response);
            Assert.AreEqual(0, unknown.Count, string.Join("\n", unknown.Take(20)));
        }

        [TestMethod]
        public void TestUAccountInfo_HasTheRootHooksAndSignerLists()
        {
            AccountInfoResponse info = Read<AccountInfoResponse>("account_info.json");

            Assert.AreEqual(Genesis, info.AccountData!.Account);
            Assert.AreEqual(true, info.AccountFlags!.DisableMasterKey);
            Assert.IsTrue(info.Hooks!.Count > 0);
            Assert.AreEqual(64, info.Hooks[0].HookHash!.Length);
            Assert.AreEqual(0, info.AllSignerLists!.Count);
            Assert.AreEqual(true, info.Validated);
            Assert.IsNull(info.QueueData);
        }

        [TestMethod]
        public void TestUAccountLinesAndOffers_GiveAmounts()
        {
            AccountLine line = Read<AccountLinesResponse>("account_lines.json").Lines!.Single();
            Assert.AreEqual(XahauAmount.Issued("TTT", line.Account!, "1000000000000000"), line.BalanceAmount);
            Assert.IsNull(line.DecodeError);

            AccountOffersResponse offers = Read<AccountOffersResponse>("account_offers.json");
            Assert.IsTrue(offers.Offers![0].TakerPays!.IsNative);
            // A token whose code spells XRP is a token here.
            Assert.IsFalse(offers.Offers[0].TakerGets!.IsNative);
            Assert.AreEqual(JsonValueKind.String, offers.Marker!.Value.ValueKind);
        }

        [TestMethod]
        public void TestUAccountTransactions_AreTheSameInEveryForm()
        {
            AccountTransactionsResponse v2 = Read<AccountTransactionsResponse>("account_tx.json");
            AccountTransactionsResponse v1 = Read<AccountTransactionsResponse>("account_tx_v1.json");
            AccountTransactionsResponse binary = Read<AccountTransactionsResponse>("account_tx_binary.json");

            string[] Ids(AccountTransactionsResponse page) => page.Transactions!.Select(tx => tx.Hash!).ToArray();
            CollectionAssert.AreEqual(Ids(v2), Ids(v1));
            CollectionAssert.AreEqual(Ids(v2), Ids(binary));
            foreach (XahauTransactionResponse transaction in
                v2.Transactions!.Concat(v1.Transactions!).Concat(binary.Transactions!))
            {
                Assert.IsNotInstanceOfType<XahauTransactionUnknown>(transaction);
                Assert.IsNotNull(transaction.Result);
            }
            Assert.AreEqual(JsonValueKind.Object, v2.Marker!.Value.ValueKind);
        }

        [TestMethod]
        [DataRow("tx.json")]
        [DataRow("tx_v1.json")]
        [DataRow("tx_binary.json")]
        [DataRow("transaction_entry.json")]
        public void TestUTransaction_EndsInTheSameClass(string fixture)
        {
            XahauTransactionResponse expected = Read<XahauTransactionResponse>("tx.json");

            XahauTransactionResponse transaction = Read<XahauTransactionResponse>(fixture);

            Assert.IsInstanceOfType(transaction, expected.GetType());
            Assert.AreEqual(expected.Hash, transaction.Hash);
            Assert.AreEqual(expected.Account, transaction.Account);
            Assert.AreEqual(expected.LedgerIndex, transaction.LedgerIndex);
            Assert.AreEqual("tesSUCCESS", transaction.Result);
            Assert.AreEqual(true, transaction.Validated);
        }

        [TestMethod]
        public void TestUTxNotFound_SaysThatTheRangeWasSearched()
        {
            XahauNodeException error = new(new XahauRawJson(System.Text.Encoding.UTF8.GetBytes(Text("tx_not_found.json"))));

            Assert.AreEqual("txnNotFound", error.Error);
            Assert.AreEqual(true, error.SearchedAll());
            Assert.IsNull(new XahauNodeException(new XahauRawJson("{\"error\":\"txnNotFound\"}"u8.ToArray())).SearchedAll());
        }

        [TestMethod]
        public void TestULedger_ReadsHashesHeadersAndBytes()
        {
            LedgerResponse hashes = Read<LedgerResponse>("ledger_hashes.json");
            XahauTransactionUnknown only = (XahauTransactionUnknown)hashes.Ledger!.Transactions![0];
            Assert.AreEqual(64, only.Hash!.Length);

            LedgerResponse full = Read<LedgerResponse>("ledger.json");
            LedgerResponse binary = Read<LedgerResponse>("ledger_binary.json");
            Assert.AreEqual(full.Ledger!.Transactions![0].Hash, binary.Ledger!.Transactions![0].Hash);
            Assert.AreEqual(hashes.Ledger.LedgerHash, full.Ledger.LedgerHash);
            Assert.IsTrue(full.Ledger.TotalCoins!.IsNative);
            Assert.IsNotNull(binary.Ledger.LedgerData);
        }

        [TestMethod]
        public void TestULedgerDataAndEntry_ReadBothForms()
        {
            foreach (string fixture in new[] { "ledger_data.json", "ledger_data_binary.json" })
            {
                LedgerDataResponse page = Read<LedgerDataResponse>(fixture);
                Assert.IsTrue(page.State!.Count > 0);
                Assert.IsFalse(page.State.Any(entry => entry is XahauLedgerEntryUnknown), fixture);
                Assert.IsNotNull(page.Marker);
            }

            XahauLedgerEntry json = Read<LedgerEntryResponse>("ledger_entry.json").Entry!;
            XahauLedgerEntry bytes = Read<LedgerEntryResponse>("ledger_entry_binary.json").Entry!;
            Assert.AreEqual(Genesis, ((AccountRootEntry)json).Account);
            Assert.AreEqual(Genesis, ((AccountRootEntry)bytes).Account);
            Assert.AreEqual(json.Index, bytes.Index);
            Assert.IsInstanceOfType<UNLReportEntry>(Read<LedgerEntryResponse>("ledger_entry_unl_report.json").Entry);
        }

        [TestMethod]
        public void TestUServerInfo_OfMainnetHasNoCurrencyAndXahAsDecimals()
        {
            ServerInfoResponse mainnet = Read<ServerInfoResponse>("server_info.json");

            Assert.IsNull(mainnet.NativeCurrencyCode);
            Assert.AreEqual(21337u, mainnet.Info!.NetworkId);
            Assert.AreEqual(0.00001m, mainnet.Info.ValidatedLedger!.BaseFeeXah);
            Assert.AreEqual(0.2m, mainnet.Info.ValidatedLedger.ReserveIncrementXah);
            Assert.AreEqual("XAH", Read<ServerInfoResponse>("server_info_testnet.json").NativeCurrencyCode);
            Assert.AreEqual(10ul, Read<ServerStateResponse>("server_state.json").State!.ValidatedLedger!.BaseFeeDrops);
        }

        [TestMethod]
        public void TestUFeeAndFeature()
        {
            FeeResponse fee = Read<FeeResponse>("fee.json");
            Assert.AreEqual("10", fee.Drops!.BaseFee!.Value);
            Assert.IsNull(fee.HookFeeDrops);
            Assert.AreEqual(256ul, fee.Levels!.ReferenceLevel);

            ServerFeaturesResponse one = Read<ServerFeaturesResponse>("feature.json");
            Assert.AreEqual("Hooks", one.Features.Single().Value.Name);
            Assert.AreEqual(4, Read<ServerFeaturesResponse>("feature_all.json").Features.Count);
        }

        [TestMethod]
        public void TestUVersion_ReadsBothForms()
        {
            Assert.AreEqual("2", Read<VersionResponse>("version.json").Version!.Last);
            Assert.AreEqual("1.0.0", Read<VersionResponse>("version_1.json").Version!.Good);
        }

        [TestMethod]
        public void TestUAnUnreadableEntry_DoesNotSpoilThePage()
        {
            AccountOffersResponse page = XahauRead<AccountOffersResponse>(
                """{"offers":[{"seq":1,"taker_pays":true,"taker_gets":"5"},7,{"seq":2,"taker_pays":"6"}]}""");

            Assert.AreEqual(3, page.Offers!.Count);
            Assert.IsNotNull(page.Offers[0].DecodeError);
            Assert.AreEqual(1u, page.Offers[0].Sequence);
            Assert.AreEqual(XahauAmount.Native(5), page.Offers[0].TakerGets);
            Assert.IsNotNull(page.Offers[1].DecodeError);
            Assert.IsNull(page.Offers[2].DecodeError);

            AccountTransactionsResponse history = XahauRead<AccountTransactionsResponse>(
                """{"transactions":[{"tx_blob":"12","ledger_index":3},5]}""");
            Assert.AreEqual(2, history.Transactions!.Count);
            Assert.IsTrue(history.Transactions.All(tx => tx is XahauTransactionUnknown));
        }

        [TestMethod]
        public void TestUOneAmendment_KeepsTheMajorityBesideIt()
        {
            // The shape of Feature1.cpp for one amendment that has a majority: the time is next to the entry.
            const string Json = """{"AB":{"enabled":false,"name":"Some","supported":true},"majority":800000000}""";
            List<string> unknown = new();

            ServerFeaturesResponse strict =
                JsonSerializer.Deserialize<ServerFeaturesResponse>(Json, XahauJsonOptions.CreateStrict(unknown))!;

            Assert.AreEqual(0, unknown.Count, string.Join("\n", unknown));
            XahauAmendment amendment = strict.Features.Single().Value;
            Assert.AreEqual(800000000u, amendment.Majority);
            Assert.AreEqual("Some", amendment.Name);
        }

        [TestMethod]
        [DataRow(4294967236L, -60L)]
        [DataRow(75L, 75L)]
        public void TestUCloseTimeOffset_IsReadAsSigned(long sent, long expected)
        {
            // NetworkOPs.cpp casts the offset to an unsigned 32-bit number.
            ServerInfoResponse info = XahauRead<ServerInfoResponse>(
                """{"info":{"validated_ledger":{"close_time_offset":SENT}}}"""
                    .Replace("SENT", sent.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

            Assert.AreEqual(expected, info.Info!.ValidatedLedger!.CloseTimeOffset);
        }

        [TestMethod]
        [DataRow("Hook", "hook")]
        [DataRow("hook", "hook")]
        [DataRow("HOOK", "hook")]
        [DataRow("RippleState", "state")]
        [DataRow("state", "state")]
        [DataRow("PayChannel", "payment_channel")]
        [DataRow("Payment_Channel", "payment_channel")]
        [DataRow("URIToken", "uri_token")]
        [DataRow("uri_token", "uri_token")]
        [DataRow("AccountRoot", "account")]
        [DataRow("something_new", "something_new")]
        public void TestUTypeFilter_IsSentUnderTheNameOfTheNode(string given, string sent)
        {
            foreach (XahauApiRequest request in new XahauApiRequest[]
            {
                new AccountObjectsRequest { Type = given },
                new LedgerDataRequest { Type = given },
                new LedgerRequest { Type = given },
            })
            {
                Assert.AreEqual(sent, Written(request, XahauNetwork.Mainnet)["type"]!.GetValue<string>(), request.Command);
            }
        }

        [TestMethod]
        public void TestUDeletionBlockersOfAnUnknownType_AreRefused()
        {
            // The node answers an empty list, which reads as "nothing blocks the deletion".
            Assert.ThrowsExactly<ArgumentException>(() => Written(
                new AccountObjectsRequest { Type = "hooks", DeletionBlockersOnly = true }, XahauNetwork.Mainnet));
        }

        [TestMethod]
        public void TestUAQueuedTransaction_HasTheHashOfItsEntry()
        {
            string hash = new('A', 64);
            JsonObject queued = new()
            {
                ["hash"] = hash,
                ["tx_json"] = new JsonObject
                {
                    ["TransactionType"] = "AccountSet",
                    ["Account"] = Genesis,
                    ["Fee"] = "10",
                    ["Sequence"] = 1,
                    ["SigningPubKey"] = "",
                },
            };
            LedgerResponse ledger = XahauRead<LedgerResponse>(
                new JsonObject { ["queue_data"] = new JsonArray(queued) }.ToJsonString());

            XahauTransactionResponse transaction = ledger.QueueData!.Single().Transaction!;

            Assert.AreEqual(hash, transaction.Hash);
            Assert.AreEqual(Genesis, transaction.Account);
        }

        [TestMethod]
        public void TestURequests_AreWrittenAsTheNodeReadsThem()
        {
            AccountInfoRequest info = new() { Account = Genesis, Ledger = XahauLedgerSpecifier.Validated, Hooks = true };
            AssertWritten(
                $$"""{"command":"account_info","api_version":2,"account":"{{Genesis}}","hooks":true,"ledger_index":"validated"}""",
                info);

            LedgerRequest byIndex = new() { Ledger = XahauLedgerSpecifier.Index(5), ApiVersion = null };
            AssertWritten("""{"command":"ledger","ledger_index":5}""", byIndex);

            LedgerCurrentRequest current = new();
            AssertWritten("""{"command":"ledger_current","api_version":2}""", current);

            LedgerDataRequest data = new()
            {
                Ledger = XahauLedgerSpecifier.Hash("AB"),
                Limit = 3,
                Marker = JsonSerializer.SerializeToElement(new { ledger = 1, seq = 2 }),
            };
            AssertWritten(
                """{"command":"ledger_data","api_version":2,"ledger_hash":"AB","limit":3,"marker":{"ledger":1,"seq":2}}""",
                data);

            GatewayBalancesRequest gateway = new() { Account = Genesis, HotWallets = new[] { Genesis } };
            AssertWritten(
                $$"""{"command":"gateway_balances","api_version":2,"account":"{{Genesis}}","hotwallet":["{{Genesis}}"]}""",
                gateway);
        }

        [TestMethod]
        public void TestUSelectors_AreWrittenUnderTheNamesOfTheNode()
        {
            const string Id = "0000000000000000000000000000000000000000000000000000000000000001";
            (XahauLedgerEntrySelector Selector, string Json)[] cases =
            {
                (XahauLedgerEntrySelector.Index(Id), $"\"index\":\"{Id}\""),
                (XahauLedgerEntrySelector.AccountRoot(Genesis), $"\"account_root\":\"{Genesis}\""),
                (XahauLedgerEntrySelector.Hook(Genesis), $"\"hook\":{{\"account\":\"{Genesis}\"}}"),
                (XahauLedgerEntrySelector.HookDefinition(Id), $"\"hook_definition\":\"{Id}\""),
                (XahauLedgerEntrySelector.HookState(Genesis, Id, Id),
                    $"\"hook_state\":{{\"account\":\"{Genesis}\",\"key\":\"{Id}\",\"namespace_id\":\"{Id}\"}}"),
                (XahauLedgerEntrySelector.UriToken(Genesis, "ipfs://x"),
                    $"\"uri_token\":{{\"account\":\"{Genesis}\",\"uri\":\"ipfs://x\"}}"),
                (XahauLedgerEntrySelector.Cron(Genesis, 9), $"\"cron\":{{\"owner\":\"{Genesis}\",\"time\":9}}"),
                (XahauLedgerEntrySelector.ImportVlSequence("ED00"), "\"import_vlseq\":{\"public_key\":\"ED00\"}"),
                (XahauLedgerEntrySelector.Random(), "\"random\":true"),
                (XahauLedgerEntrySelector.Raw("new_kind", new JsonObject { ["a"] = 1 }), "\"new_kind\":{\"a\":1}"),
            };

            foreach ((XahauLedgerEntrySelector selector, string json) in cases)
            {
                AssertWritten($"{{\"command\":\"ledger_entry\",\"api_version\":2,{json}}}",
                    new LedgerEntryRequest { Selector = selector });
            }

            Assert.ThrowsExactly<ArgumentException>(() => Written(new LedgerEntryRequest(), XahauNetwork.Mainnet));
        }

        [TestMethod]
        public void TestUXAddresses_BecomeClassicWhereTheyAreOfTheNetwork()
        {
            string main = XrplAddressCodec.ClassicAddressToXAddress(Genesis, null, isTest: false);
            string tagged = XrplAddressCodec.ClassicAddressToXAddress(Genesis, 7, isTest: false);
            string test = XrplAddressCodec.ClassicAddressToXAddress(Genesis, null, isTest: true);

            Assert.AreEqual(Genesis, Written(new AccountInfoRequest { Account = main }, XahauNetwork.Mainnet)["account"]!.GetValue<string>());
            JsonObject selector = Written(
                new LedgerEntryRequest { Selector = XahauLedgerEntrySelector.RippleState(main, main, "USD") },
                XahauNetwork.Mainnet);
            Assert.AreEqual(Genesis, selector["ripple_state"]!["accounts"]![1]!.GetValue<string>());
            JsonObject oracles = Written(
                new GetAggregatePriceRequest { Oracles = new[] { new OracleIdentifier { Account = main, OracleDocumentId = 1 } } },
                XahauNetwork.Mainnet);
            Assert.AreEqual(Genesis, oracles["oracles"]![0]!["account"]!.GetValue<string>());
            // Left for the check of the client, which refuses the request.
            Assert.AreEqual(test, Written(new AccountInfoRequest { Account = test }, XahauNetwork.Mainnet)["account"]!.GetValue<string>());

            ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(
                () => Written(new AccountLinesRequest { Account = Genesis, Peer = tagged }, XahauNetwork.Mainnet));
            StringAssert.Contains(refused.Message, "'peer'");
        }

        private static JsonObject Written(XahauApiRequest request, XahauNetwork network)
        {
            JsonObject json = JsonSerializer.SerializeToNode(request, request.GetType(), XahauJsonOptions.Default)!.AsObject();
            request.Complete(json, network);
            return json;
        }

        private static void AssertWritten(string expected, XahauApiRequest request)
        {
            JsonObject actual = Written(request, XahauNetwork.Mainnet);
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());
        }

        private static string Text(string fixture) => NetworkVectors.Response("rpc/" + fixture);

        private static T Read<T>(string fixture) => NetworkVectors.Read<T>(Text(fixture));

        private static T XahauRead<T>(string json) => NetworkVectors.Read<T>(json);
    }
}
