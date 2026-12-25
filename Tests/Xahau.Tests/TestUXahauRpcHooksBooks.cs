using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// The classes for hooks, order books and paths. The recorded answers in <c>Fixtures/Responses/rpc</c> are from the
    /// public mainnet, 2026-12-24.
    /// </summary>
    [TestClass]
    public class TestUXahauRpcHooksBooks
    {
        private const string Genesis = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Other = "rDNSBbqxpCHSPC5XZZU1Acy1uDjRStFt37";

        [TestMethod]
        [DataRow("book_offers.json", typeof(BookOffersResponse))]
        [DataRow("book_changes.json", typeof(BookChangesResponse))]
        [DataRow("ripple_path_find.json", typeof(RipplePathFindResponse))]
        [DataRow("ripple_path_find_ledger.json", typeof(RipplePathFindResponse))]
        public void TestUStrictMode_KnowsEveryMember(string fixture, Type type)
        {
            List<string> unknown = new();

            object? response = JsonSerializer.Deserialize(Text(fixture), type, XahauJsonOptions.CreateStrict(unknown));

            Assert.IsNotNull(response);
            Assert.AreEqual(0, unknown.Count, string.Join("\n", unknown.Take(20)));
        }

        [TestMethod]
        public void TestUBookOffers_ReadTheFundedAmounts()
        {
            IReadOnlyList<BookOffer> offers = Read<BookOffersResponse>("book_offers.json").Offers!;

            // Funded in full: the node sends no funded amounts.
            Assert.IsNull(offers[0].TakerGetsFunded);
            Assert.AreEqual(offers[0].TakerGets, offers[0].FundedTakerGets);
            Assert.AreEqual(XahauAmount.Native(66_964_834), offers[0].FundedTakerPays);
            Assert.AreEqual(false, offers[0].IsUnfunded);
            Assert.IsNotNull(offers[0].OwnerFunds);
            // Dust: something is left to give, and it costs nothing.
            Assert.AreEqual("0.0000000924", offers[2].FundedTakerGets!.Value);
            Assert.AreEqual(XahauAmount.Native(0), offers[2].FundedTakerPays);
            Assert.AreEqual(true, offers[2].IsUnfunded);
            Assert.IsNull(offers[2].OwnerFunds, "only the first offer of an owner has it");
            // Not funded at all.
            Assert.AreEqual("0", offers[3].FundedTakerGets!.Value);
            Assert.AreEqual(true, offers[3].IsUnfunded);
        }

        [TestMethod]
        public void TestUBookOffers_APartAndAnUnreadableFundedAmount()
        {
            BookOffersResponse page = XahauRead<BookOffersResponse>(
                $$$"""
                {"offers":[
                {"TakerPays":"10000000","TakerGets":{"currency":"USD","issuer":"{{{Genesis}}}","value":"10"},
                 "taker_pays_funded":"4000000","taker_gets_funded":{"currency":"USD","issuer":"{{{Genesis}}}","value":"4"}},
                {"TakerPays":"10000000","TakerGets":"5","taker_pays_funded":true,"taker_gets_funded":false}]}
                """);

            BookOffer partly = page.Offers![0];
            Assert.AreEqual(XahauAmount.Native(4_000_000), partly.FundedTakerPays);
            Assert.AreEqual(XahauAmount.Issued("USD", Genesis, "4"), partly.FundedTakerGets);
            Assert.AreEqual(false, partly.IsUnfunded);

            // Absent means funded in full, so what could not be read must not look absent.
            BookOffer broken = page.Offers[1];
            Assert.IsNotNull(broken.DecodeError);
            Assert.IsNull(broken.FundedTakerGets);
            Assert.IsNull(broken.FundedTakerPays);
            Assert.IsNull(broken.IsUnfunded);
        }

        [TestMethod]
        public void TestUBookChanges_GiveAmounts()
        {
            BookChange change = Read<BookChangesResponse>("book_changes.json").Changes!.Single();

            Assert.AreEqual(XahauAmount.Native(428_213_372), change.AmountA);
            Assert.AreEqual("EVR", change.AmountB!.Currency);
            Assert.AreEqual("rEvernodee8dJLaFsujS6q1EiXvZYmHXr8", change.AmountB.Issuer);
        }

        [TestMethod]
        public void TestUPaths_AreReadWithTheirSteps()
        {
            RipplePathFindResponse found = Read<RipplePathFindResponse>("ripple_path_find.json");
            RipplePathFindResponse inLedger = Read<RipplePathFindResponse>("ripple_path_find_ledger.json");

            XahauPathAlternative alternative = found.Alternatives!.Single();
            Assert.AreEqual(XahauAmount.Native(89), alternative.SourceAmount);
            Assert.AreEqual(48, alternative.PathsComputed!.Single().Single().Type);
            Assert.IsNull(found.LedgerIndex);
            Assert.IsNotNull(inLedger.LedgerIndex);
            Assert.AreEqual(true, inLedger.Validated);

            List<string> unknown = new();
            XahauPathFindUpdate update = JsonSerializer.Deserialize<XahauPathFindUpdate>(
                $$"""{"type":"path_find","source_account":"{{Genesis}}","full_reply":false,"alternatives":[],"id":"a"}""",
                XahauJsonOptions.CreateStrict(unknown))!;
            Assert.AreEqual(0, unknown.Count, string.Join("\n", unknown));
            Assert.AreEqual(false, update.FullReply);
            Assert.AreEqual("actNotFound", XahauRead<XahauPathFindUpdate>(
                """{"type":"path_find","error":"actNotFound","error_code":19,"error_message":"Account not found."}""").Error);
        }

        [TestMethod]
        public void TestUNamespaceEntries_GiveKeysAndDataAsBytes()
        {
            AccountNamespaceResponse page = XahauRead<AccountNamespaceResponse>(
                $$"""{"namespace_entries":[{"LedgerEntryType":"HookState","HookStateKey":"{{new string('0', 62)}}61","HookStateData":"6263"}],"marker":"A,B","limit":10}""");

            HookStateEntry entry = (HookStateEntry)page.Entries!.Single();
            Assert.AreEqual(32, entry.Key!.Length);
            Assert.AreEqual((byte)'a', entry.Key[31]);
            CollectionAssert.AreEqual("bc"u8.ToArray(), entry.Data);
            Assert.IsFalse(page.MarkerNotFound);
            Assert.IsTrue(XahauRead<AccountNamespaceResponse>("""{"namespace_entries":[],"account_objects":[]}""").MarkerNotFound);
        }

        [TestMethod]
        public async Task TestUNamespaceWalk_DoesNotEndShortWithoutAnError()
        {
            const string Info = "{\"info\":{\"network_id\":21337},\"native_currency_code\":\"XAH\"}";
            int asked = 0;
            using ScriptedNode node = new((session, request) => session.AnswerAsync(
                request,
                request.Command == "server_info" ? Info
                    : ++asked == 1 ? "{\"ledger_hash\":\"AA\",\"namespace_entries\":[],\"marker\":\"A,B\"}"
                    : "{\"ledger_hash\":\"AA\",\"namespace_entries\":[],\"account_objects\":[]}"));
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();
            int pages = 0;

            await Assert.ThrowsExactlyAsync<XrplException>(async () =>
            {
                await foreach (XahauResponse<AccountNamespaceResponse> _ in client.RequestPages(
                    new AccountNamespaceRequest { Account = Genesis, NamespaceId = new string('0', 64) }))
                {
                    pages++;
                }
            });

            Assert.AreEqual(1, pages);
        }

        [TestMethod]
        public void TestURequests_AreWrittenAsTheNodeReadsThem()
        {
            string main = XrplAddressCodec.ClassicAddressToXAddress(Genesis, null, isTest: false);

            AssertWritten(
                $$"""{"command":"book_offers","api_version":2,"taker_pays":{"currency":"XAH"},"taker_gets":{"currency":"USD","issuer":"{{Genesis}}"},"taker":"{{Genesis}}","limit":5,"ledger_index":"validated"}""",
                new BookOffersRequest
                {
                    TakerPays = XahauIssue.Native,
                    TakerGets = XahauIssue.Issued("USD", Genesis),
                    Taker = main,
                    Limit = 5,
                    Ledger = XahauLedgerSpecifier.Validated,
                });
            AssertWritten(
                $$"""{"command":"path_find","api_version":2,"subcommand":"create","source_account":"{{Genesis}}","destination_account":"{{Other}}","destination_amount":"-1","send_max":"7","source_currencies":[{"currency":"XAH"},{"currency":"USD","issuer":"{{Genesis}}"}]}""",
                new PathFindCreateRequest
                {
                    SourceAccount = main,
                    DestinationAccount = Other,
                    DestinationAmount = XahauAmount.Native(-1),
                    SendMax = XahauAmount.Native(7),
                    SourceCurrencies = new[] { new XahauSourceCurrency("XAH"), new XahauSourceCurrency("USD", main) },
                });
            AssertWritten("""{"command":"path_find","api_version":2,"subcommand":"close"}""", new PathFindCloseRequest());
            AssertWritten("""{"command":"path_find","api_version":2,"subcommand":"status"}""", new PathFindStatusRequest());
        }

        [TestMethod]
        public void TestUSimulate_RefusesWhatIsSignedOrSecret()
        {
            JsonObject unsigned = Payment();
            unsigned["TxnSignature"] = "";
            unsigned["SigningPubKey"] = "";
            Check(new JsonObject { ["command"] = "simulate", ["tx_json"] = unsigned });
            Check(new JsonObject { ["command"] = "simulate", ["tx_blob"] = XahauBinary.Encode(Payment()) });

            JsonObject signed = Payment();
            signed["TxnSignature"] = "DEADBEEF";
            JsonObject multiSigned = Payment();
            multiSigned["SigningPubKey"] = "";
            multiSigned["Signers"] = new JsonArray(new JsonObject
            {
                ["Signer"] = new JsonObject
                {
                    ["Account"] = Other,
                    ["SigningPubKey"] = "ED" + new string('1', 64),
                    ["TxnSignature"] = "DEADBEEF",
                },
            });
            JsonObject[] refused =
            {
                new() { ["tx_json"] = signed.DeepClone() },
                new() { ["tx_json"] = multiSigned.DeepClone() },
                new() { ["tx_blob"] = XahauBinary.Encode(signed) },
                new() { ["tx_blob"] = XahauBinary.Encode(multiSigned) },
                new() { ["tx_blob"] = "1200FF" },
                new() { ["tx_blob"] = 5 },
                new() { ["tx_json"] = Payment(), ["secret"] = "s" },
                new() { ["tx_json"] = new JsonObject { ["seed"] = "s" } },
            };
            foreach (JsonObject request in refused)
            {
                request["command"] = "simulate";
                ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => Check(request), request.ToJsonString());
                Assert.IsFalse(error.Message.Contains("DEADBEEF", StringComparison.Ordinal));
            }
            // Other methods carry signed transactions.
            Check(new JsonObject { ["command"] = "submit", ["tx_blob"] = XahauBinary.Encode(signed) });
        }

        [TestMethod]
        public void TestUSimulate_ChecksWhatWouldBeSent()
        {
            JsonObject lower = Payment();
            lower["txnSignature"] = "DEADBEEF";
            JsonObject signed = Payment();
            signed["TxnSignature"] = "DEADBEEF";
            Dictionary<string, object> wrapped = new() { ["TransactionType"] = "Payment", ["TxnSignature"] = "DEADBEEF" };
            JsonObject[] refused =
            {
                new() { ["tx_json"] = lower },
                new() { ["tx_json"] = JsonValue.Create(wrapped) },
                new() { ["tx_json"] = Payment(), ["more"] = JsonValue.Create(new Dictionary<string, string> { ["seed"] = "s" }) },
                new() { ["tx_json"] = signed.ToJsonString() },
                new() { ["tx_json"] = new JsonArray(Payment()) },
                new() { ["tx_json"] = 5 },
                new() { ["Tx_Blob"] = XahauBinary.Encode(signed.DeepClone()) },
            };
            foreach (JsonObject request in refused)
            {
                request["command"] = "simulate";
                Assert.ThrowsExactly<ArgumentException>(() => Check(request), request.ToJsonString());
            }

            Dictionary<string, object> unsigned = new() { ["TransactionType"] = "Payment", ["TxnSignature"] = "" };
            Check(new JsonObject { ["command"] = "simulate", ["tx_json"] = JsonValue.Create(unsigned) });
        }

        [TestMethod]
        public void TestUSimulateAndHookValidate_ReadBinaryAndTheLog()
        {
            SimulateResponse binary = XahauRead<SimulateResponse>(
                $$"""{"applied":false,"engine_result":"temBAD_FEE","engine_result_code":-299,"ledger_index":5,"tx_blob":"{{XahauBinary.Encode(Payment())}}"}""");
            Assert.AreEqual(Genesis, binary.Transaction!.Account);
            Assert.IsNull(binary.Meta);
            Assert.AreEqual(-299, binary.EngineResultCode);

            HookValidateResponse bad = XahauRead<HookValidateResponse>("""{"valid":false,"log":["a","b"]}""");
            Assert.AreEqual(2, bad.Log!.Count);
            Assert.IsNull(bad.InstructionCountHook);
        }

        private static JsonObject Payment() => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Genesis,
            ["Destination"] = Other,
            ["Amount"] = "1",
            ["Fee"] = "10",
            ["Sequence"] = 1,
        };

        private static void Check(JsonObject request) => OutgoingRequest.Check(request, XahauNetwork.Mainnet);

        private static void AssertWritten(string expected, XahauApiRequest request)
        {
            JsonObject actual =
                JsonSerializer.SerializeToNode(request, request.GetType(), XahauJsonOptions.Default)!.AsObject();
            request.Complete(actual, XahauNetwork.Mainnet);
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());
        }

        private static string Text(string fixture) => NetworkVectors.Response("rpc/" + fixture);

        private static T Read<T>(string fixture) => NetworkVectors.Read<T>(Text(fixture));

        private static T XahauRead<T>(string json) => NetworkVectors.Read<T>(json);
    }
}
