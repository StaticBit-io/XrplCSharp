using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;

namespace Xahau.Tests
{
    /// <summary>
    /// The comparison of a quote with the metadata of a transaction. The stand tests are only as good as this: each thing
    /// that it compares has a case here in which one digit of it is wrong.
    /// </summary>
    [TestClass]
    public class TestUQuoteComparison
    {
        private const string Sender = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
        private const string Gateway = "rDCoqEkGfyjCZRi67cVYpUmgR5U2LdcztB";
        private const string Fresh = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        private const string Gone = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";

        private const string UsdHex = "0000000000000000000000005553440000000000";
        private const string EurHex = "0000000000000000000000004555520000000000";

        private const string OfferTaken = "A000000000000000000000000000000000000000000000000000000000000001";
        private const string OfferInPart = "A000000000000000000000000000000000000000000000000000000000000002";
        private const string OfferPlaced = "A000000000000000000000000000000000000000000000000000000000000003";
        private const string OfferOwn = "A000000000000000000000000000000000000000000000000000000000000004";
        private const string Directory = "89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E08561F9E80BD3EFEC2";
        private const ulong Quality = 0x561F9E80BD3EFEC2UL;

        [TestMethod]
        public void TestUAQuoteThatIsTheLedgerHasNoDifference()
        {
            AssertEqualTo(new Parts().Offer(), OfferResponse());
            AssertEqualTo(new Parts().Payment(), PaymentResponse());
        }

        [TestMethod]
        [DataRow("account balance before")]
        [DataRow("account balance")]
        [DataRow("account owner count")]
        [DataRow("account sequence")]
        [DataRow("account that is not new")]
        [DataRow("account only in the quote")]
        [DataRow("account only in the ledger")]
        [DataRow("line balance before")]
        [DataRow("line balance")]
        [DataRow("line currency")]
        [DataRow("line seen from the other side")]
        [DataRow("new line with a balance before")]
        [DataRow("deleted line with a balance")]
        [DataRow("line only in the quote")]
        [DataRow("line only in the ledger")]
        [DataRow("offer owner")]
        [DataRow("offer pays left")]
        [DataRow("offer gets left")]
        [DataRow("offer paid")]
        [DataRow("offer received")]
        [DataRow("deleted offer with a rest")]
        [DataRow("offer only in the quote")]
        [DataRow("offer only in the ledger")]
        [DataRow("placed id")]
        [DataRow("placed pays")]
        [DataRow("placed gets")]
        [DataRow("placed quality")]
        [DataRow("placed only in the ledger")]
        [DataRow("spent")]
        [DataRow("spent of another issuer")]
        [DataRow("received")]
        public void TestUOneWrongThingOfAnOfferQuoteIsADifference(string what)
        {
            Parts parts = new();
            switch (what)
            {
                case "account balance before": parts.Accounts[0] = SenderAccount(before: 50_000_001); break;
                case "account balance": parts.Accounts[0] = SenderAccount(balance: 44_999_001); break;
                case "account owner count": parts.Accounts[0] = SenderAccount(ownerCount: 3); break;
                case "account sequence": parts.Accounts[0] = SenderAccount(sequence: 7); break;
                case "account that is not new": parts.Accounts[0] = SenderAccount(isNew: true); break;
                case "account only in the quote": parts.Accounts.Add(new(Gateway, false, Xah(1), Xah(2), 0, 1)); break;
                case "account only in the ledger": parts.Accounts.RemoveAt(1); break;
                case "line balance before": parts.Lines[0] = GatewayLine("-1.000000000000002", "-7.123456789012346"); break;
                case "line balance": parts.Lines[0] = GatewayLine("-1.000000000000001", "-7.123456789012347"); break;
                case "line currency":
                    parts.Lines[0] = new(Gateway, Sender, "EUR",
                        XahauAmount.Issued("EUR", Sender, "-1.000000000000001"),
                        XahauAmount.Issued("EUR", Sender, "-7.123456789012346"));
                    break;
                case "line seen from the other side": parts.Lines[0] = parts.Lines[0].SeenBy(Sender); break;
                case "new line with a balance before": parts.Lines[2] = NewLine("0", "3"); break;
                case "deleted line with a balance": parts.Lines[3] = DeletedLine("2", "0"); break;
                case "line only in the quote":
                    parts.Lines.Add(new(Maker, Sender, "USD", null, XahauAmount.Issued("USD", Sender, "1")));
                    break;
                case "line only in the ledger": parts.Lines.RemoveAt(1); break;
                case "offer owner": parts.Offers[0] = TakenOffer(owner: Gateway); break;
                case "offer pays left": parts.Offers[1] = PartOffer(pays: 3_000_001); break;
                case "offer gets left": parts.Offers[1] = PartOffer(gets: "3.376543210987656"); break;
                case "offer paid": parts.Offers[1] = PartOffer(paid: "3.623456789012346"); break;
                case "offer received": parts.Offers[1] = PartOffer(received: 3_000_001); break;
                case "deleted offer with a rest":
                    parts.Offers[0] = new(OfferTaken, Maker, XahauOfferChange.TakenInPart, Xah(0), Usd("0"), Xah(2_000_000), Usd("2.5"));
                    break;
                case "offer only in the quote":
                    parts.Offers.Add(new(OfferOwn, Maker, XahauOfferChange.Unfunded, null, null, Xah(0), Usd("0")));
                    break;
                case "offer only in the ledger": parts.Offers.RemoveAt(0); break;
                case "placed id": parts.Placed = PlacedOffer(id: OfferOwn); break;
                case "placed pays": parts.Placed = PlacedOffer(pays: "4.376543210987656"); break;
                case "placed gets": parts.Placed = PlacedOffer(gets: 4_000_001); break;
                case "placed quality": parts.Placed = PlacedOffer(quality: Quality + 1); break;
                case "placed only in the ledger": parts.Placed = null; break;
                case "spent": parts.Spent = Xah(5_000_001); break;
                case "spent of another issuer":
                    parts.Spent = XahauAmount.Issued("USD", Gateway, "5");
                    break;
                case "received": parts.Received = Usd("6.123456789012346"); break;
                default: throw new ArgumentException(what);
            }

            AssertDiffers(parts.Offer(), OfferResponse(), Named(what));
        }

        // The members that each wrong thing has to be named by, and no others.
        private static string[] Named(string what) => what switch
        {
            "account balance before" => [$"account {Sender} BalanceBefore"],
            "account balance" => [$"account {Sender} Balance"],
            "account owner count" => [$"account {Sender} OwnerCount"],
            "account sequence" => [$"account {Sender} Sequence"],
            "account that is not new" => [$"account {Sender} IsNew"],
            "account only in the quote" => [$"account {Gateway}"],
            "account only in the ledger" => [$"account {Maker}"],
            "line balance before" => [$"line {Gateway} {Sender} {UsdHex} BalanceBefore"],
            "line balance" => [$"line {Gateway} {Sender} {UsdHex} Balance"],
            "line currency" => [$"line {Gateway} {Sender} {UsdHex}", $"line {Gateway} {Sender} {EurHex}"],
            "line seen from the other side" => [$"line {Gateway} {Sender} {UsdHex}", $"line {Sender} {Gateway} {UsdHex}"],
            "new line with a balance before" => [$"line {Fresh} {Gateway} {UsdHex} BalanceBefore"],
            "deleted line with a balance" => [$"line {Gone} {Gateway} {UsdHex} Balance"],
            "line only in the quote" => [$"line {Maker} {Sender} {UsdHex}"],
            "line only in the ledger" => [$"line {Maker} {Gateway} {UsdHex}"],
            "offer owner" => [$"offer {OfferTaken} Owner"],
            "offer pays left" => [$"offer {OfferInPart} TakerPays"],
            "offer gets left" => [$"offer {OfferInPart} TakerGets"],
            "offer paid" => [$"offer {OfferInPart} Paid"],
            "offer received" => [$"offer {OfferInPart} Received"],
            "deleted offer with a rest" => [$"offer {OfferTaken} TakerPays", $"offer {OfferTaken} TakerGets"],
            "offer only in the quote" => [$"offer {OfferOwn}"],
            "offer only in the ledger" => [$"offer {OfferTaken}"],
            "placed id" => [$"placed offer {OfferOwn}", $"placed offer {OfferPlaced}"],
            "placed pays" => ["Placed TakerPays"],
            "placed gets" => ["Placed TakerGets"],
            "placed quality" => ["Placed Quality"],
            "placed only in the ledger" => [$"placed offer {OfferPlaced}"],
            "spent" => ["Spent"],
            "spent of another issuer" => ["Spent"],
            "received" => ["Received"],
            _ => throw new ArgumentException(what),
        };

        [TestMethod]
        public void TestUAResultThatTheLedgerDoesNotHaveIsADifference()
        {
            JsonObject killed = OfferJson();
            killed["meta"]!["TransactionResult"] = "tecKILLED";
            // What only a success has is then wrong too.
            AssertDiffers(new Parts().Offer(), Read(killed), "EngineResult", "Spent", "Received");

            Parts failed = new()
            {
                Result = "tecKILLED", Lines = [], Offers = [], Placed = null, Accounts = [SenderAccount()],
            };
            JsonObject dry = OfferJson();
            dry["meta"]!["TransactionResult"] = "tecPATH_DRY";
            Nodes(dry).Clear();
            Nodes(dry).Add(Modified("AccountRoot", "B1", Root(Sender, "44999000", 2, 6),
                new JsonObject { ["Balance"] = "50000000", ["OwnerCount"] = 1, ["Sequence"] = 5 }));
            AssertDiffers(failed.Offer(), Read(dry), "EngineResult");
        }

        [TestMethod]
        public void TestUAnAccountThatTheLedgerAloneDeletesOrMakesIsADifference()
        {
            JsonObject deleted = OfferJson();
            Nodes(deleted)[1] = new JsonObject
            {
                ["DeletedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "AccountRoot",
                    ["LedgerIndex"] = "B2",
                    ["FinalFields"] = Root(Maker, "55000000", 3, 10),
                    ["PreviousFields"] = new JsonObject { ["Balance"] = "50000000" },
                },
            };
            AssertDiffers(new Parts().Offer(), Read(deleted), $"account {Maker}");

            JsonObject made = OfferJson();
            Nodes(made).Add(new JsonObject
            {
                ["CreatedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "AccountRoot",
                    ["LedgerIndex"] = "B9",
                    ["NewFields"] = new JsonObject { ["Account"] = Gateway, ["Balance"] = "1000000", ["Sequence"] = 9 },
                },
            });
            AssertDiffers(new Parts().Offer(), Read(made), $"account {Gateway}");
        }

        [TestMethod]
        public void TestUALockThatTheLedgerChangesIsADifference()
        {
            JsonObject response = OfferJson();
            Nodes(response)[2]!["ModifiedNode"]!["PreviousFields"]!["LockCount"] = 1;

            AssertDiffers(new Parts().Offer(), Read(response), $"line {Gateway} {Sender} {UsdHex}");
        }

        [TestMethod]
        public void TestUAPlacedOfferThatTheLedgerDoesNotHaveIsADifference()
        {
            JsonObject response = OfferJson();
            Remove(response, OfferPlaced);

            AssertDiffers(new Parts().Offer(), Read(response), $"placed offer {OfferPlaced}");
        }

        [TestMethod]
        public void TestUAPaymentIsComparedWithWhatWasDelivered()
        {
            Parts parts = new() { Placed = null };
            parts.Received = Usd("6.123456789012346");
            AssertDiffers(parts.Payment(), PaymentResponse(), "Received");

            // All of the amount was delivered, so a quote that says "in part" differs, and the other way round.
            AssertDiffers(
                new Parts { Placed = null }.Payment(isDeliveredInFull: false), PaymentResponse(), "IsDeliveredInFull");
            JsonObject less = PaymentJson();
            less["Amount"] = Token(Gateway, "7");
            AssertDiffers(new Parts { Placed = null }.Payment(), Read(less), "IsDeliveredInFull");
            AssertEqualTo(new Parts { Placed = null }.Payment(isDeliveredInFull: false), Read(less));
        }

        // The sender's own offer is taken too: the balances show what left less what came back.
        [TestMethod]
        public void TestUWhatAnOwnOfferGotAndGaveIsPartOfSpentAndReceived()
        {
            JsonObject response = OfferJson();
            Nodes(response).Add(Modified("Offer", OfferOwn,
                new JsonObject { ["Account"] = Sender, ["TakerPays"] = "2000000", ["TakerGets"] = Token(Gateway, "3.5") },
                new JsonObject { ["TakerPays"] = "3000000", ["TakerGets"] = Token(Gateway, "5") }));

            Parts gross = new();
            gross.Offers.Add(new(OfferOwn, Sender, XahauOfferChange.TakenInPart, Xah(2_000_000), Usd("3.5"),
                Xah(1_000_000), Usd("1.5")));
            gross.Spent = Xah(6_000_000);
            gross.Received = Usd("7.623456789012345");
            AssertEqualTo(gross.Offer(), Read(response));

            gross.Spent = Xah(5_000_000);
            AssertDiffers(gross.Offer(), Read(response), "Spent");
            gross.Spent = Xah(6_000_000);
            gross.Received = Usd("6.123456789012345");
            AssertDiffers(gross.Offer(), Read(response), "Received");
        }

        // Balances of 16 digits differ by more digits than an amount has: what is left of them is cut.
        [TestMethod]
        public void TestUADifferenceOfBalancesIsCutToSixteenDigits()
        {
            JsonObject response = OfferJson();
            response["TakerGets"] = Token(Gateway, "1234567890123455");
            response["TakerPays"] = "7000000";
            JsonArray nodes = Nodes(response);
            nodes.Clear();
            nodes.Add(Modified("AccountRoot", "B1",
                Root(Sender, "56999000", 2, 6), new JsonObject { ["Balance"] = "50000000", ["Sequence"] = 5 }));
            nodes.Add(Line("ModifiedNode", "C1", Gateway, Sender, "-0.01", "-1234567890123456"));

            Parts parts = new() { Placed = null, Spent = Usd("1234567890123455"), Received = Xah(7_000_000) };
            parts.Accounts = [new(Sender, false, Xah(50_000_000), Xah(56_999_000), 2, 6)];
            parts.Lines = [GatewayLine("-1234567890123456", "-0.01")];
            parts.Offers = [];

            AssertEqualTo(parts.Offer(), Read(response));
        }

        [TestMethod]
        public void TestUAnUncertainAccountMayDifferInXahAndOwnerCountOnly()
        {
            Parts parts = new();
            parts.Accounts[1] = new(Maker, false, Xah(50_000_000), Xah(1), 99, 10);
            AssertDiffers(parts.Offer(), OfferResponse(), $"account {Maker} Balance", $"account {Maker} OwnerCount");

            parts.Uncertain = [Maker];
            AssertEqualTo(parts.Offer(), OfferResponse());

            parts.Accounts[1] = new(Maker, false, Xah(50_000_000), Xah(1), 99, 11);
            AssertDiffers(parts.Offer(), OfferResponse(), $"account {Maker} Sequence");

            // Only the quote changes it: XAH and the owner count may be so, a new account may not.
            parts.Accounts[1] = new(Maker, false, Xah(50_000_000), Xah(55_000_000), 3, 10);
            parts.Accounts.Add(new(Gateway, false, Xah(2), Xah(1), 0, 1));
            parts.Uncertain = [Maker, Gateway];
            AssertEqualTo(parts.Offer(), OfferResponse());
            parts.Accounts[2] = new(Gateway, true, Xah(0), Xah(1), 0, 1);
            AssertDiffers(parts.Offer(), OfferResponse(), $"account {Gateway}");
        }

        // A line whose reserve flags alone change is one that the quote has to have, and a node that was only threaded is not.
        [TestMethod]
        public void TestUALineIsOneThatChangedInBalanceOrFlags()
        {
            JsonObject response = OfferJson();
            Nodes(response).Add(new JsonObject
            {
                ["ModifiedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "RippleState",
                    ["LedgerIndex"] = "C9",
                    ["FinalFields"] = LineFields(Gateway, Maker, "0"),
                    ["PreviousFields"] = new JsonObject { ["Flags"] = 0 },
                },
            });
            AssertDiffers(new Parts().Offer(), Read(response), $"line {Gateway} {Maker} {UsdHex}");

            Parts parts = new();
            parts.Lines.Add(new(Gateway, Maker, "USD", XahauAmount.Issued("USD", Maker, "0"), XahauAmount.Issued("USD", Maker, "0")));
            AssertEqualTo(parts.Offer(), Read(response));

            JsonObject threaded = OfferJson();
            Nodes(threaded).Add(new JsonObject
            {
                ["ModifiedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "RippleState",
                    ["LedgerIndex"] = "C9",
                    ["PreviousTxnID"] = Directory,
                },
            });
            AssertEqualTo(new Parts().Offer(), Read(threaded));
        }

        // Both assets on the one line between the sender and the gateway: its balance shows only the difference.
        [TestMethod]
        [DataRow("OfferCreate")]
        [DataRow("Payment")]
        public void TestUWhereOneLineCarriesBothAssetsTheDifferenceIsCompared(string type)
        {
            JsonObject response = type == "Payment" ? PaymentJson() : OfferJson();
            if (type == "Payment")
            {
                response["Destination"] = Sender;
                response["Amount"] = Token(Gateway, "10");
                response["SendMax"] = Token(Gateway, "8");
                response["meta"]!["delivered_amount"] = Token(Gateway, "10");
            }
            else
            {
                response["TakerPays"] = Token(Gateway, "10");
                response["TakerGets"] = Token(Sender, "8");
            }
            JsonArray nodes = Nodes(response);
            nodes.Clear();
            nodes.Add(Modified("AccountRoot", "B1",
                Root(Sender, "49999000", 2, 6), new JsonObject { ["Balance"] = "50000000", ["Sequence"] = 5 }));
            nodes.Add(Line("ModifiedNode", "C1", Gateway, Sender, "-2", "0"));

            Parts parts = new() { Placed = null };
            parts.Accounts = [new(Sender, false, Xah(50_000_000), Xah(49_999_000), 2, 6)];
            parts.Lines = [GatewayLine("0", "-2")];
            parts.Offers = [];
            string issuer = type == "Payment" ? Gateway : Sender;
            XahauQuote Quote(string spent, string received, string spentIssuer)
            {
                parts.Spent = XahauAmount.Issued("USD", spentIssuer, spent);
                parts.Received = Usd(received);
                return type == "Payment" ? parts.Payment() : parts.Offer();
            }

            AssertEqualTo(Quote("8", "10", issuer), Read(response));
            AssertDiffers(Quote("9", "10", issuer), Read(response), "Spent less Received");
            AssertDiffers(Quote("8", "10", Maker), Read(response), "Spent asset");
        }

        // The sender pays itself the gateway's USD with its own, and the offer that gives the gateway's is its own too:
        // those 12 go from the sender to the sender, and its lines show the 10 that left.
        [TestMethod]
        public void TestUOnOneLineWhatAnOwnOfferGaveAndGotCounts()
        {
            JsonObject response = PaymentJson();
            response["Destination"] = Sender;
            response["Amount"] = Token(Gateway, "12");
            response["SendMax"] = Token(Sender, "10");
            response["meta"]!["delivered_amount"] = Token(Gateway, "12");
            JsonArray nodes = Nodes(response);
            nodes.Clear();
            nodes.Add(Modified("AccountRoot", "B1",
                Root(Sender, "49999000", 1, 6),
                new JsonObject { ["Balance"] = "50000000", ["OwnerCount"] = 2, ["Sequence"] = 5 }));
            nodes.Add(Line("ModifiedNode", "C1", Gateway, Sender, "10", "0"));
            nodes.Add(new JsonObject
            {
                ["DeletedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "Offer",
                    ["LedgerIndex"] = OfferOwn,
                    ["FinalFields"] = new JsonObject
                    {
                        ["Account"] = Sender, ["TakerPays"] = "0", ["TakerGets"] = Token(Gateway, "0"),
                    },
                    ["PreviousFields"] = new JsonObject { ["TakerPays"] = "1000000", ["TakerGets"] = Token(Gateway, "12") },
                },
            });

            Parts parts = new() { Placed = null };
            parts.Accounts = [new(Sender, false, Xah(50_000_000), Xah(49_999_000), 1, 6)];
            parts.Lines = [GatewayLine("0", "10")];
            parts.Offers = [new(OfferOwn, Sender, XahauOfferChange.Taken, null, null, Xah(1_000_000), Usd("12"))];
            XahauQuote Quote(string spent)
            {
                parts.Spent = XahauAmount.Issued("USD", Sender, spent);
                parts.Received = Usd("12");
                return parts.Payment();
            }

            AssertEqualTo(Quote("10"), Read(response));
            AssertDiffers(Quote("22"), Read(response), "Spent less Received");
        }

        // An offer of one line is the one whose two numbers the ledger does not give each.
        [TestMethod]
        public void TestUACallerIsToldWhereOnlyTheDifferenceIsCompared()
        {
            Assert.IsTrue(QuoteComparison.ComparesSpentAndReceivedApart(OfferResponse()));
            Assert.IsTrue(QuoteComparison.ComparesSpentAndReceivedApart(PaymentResponse()));

            JsonObject response = OfferJson();
            response["TakerPays"] = Token(Gateway, "10");
            response["TakerGets"] = Token(Sender, "8");
            Assert.IsFalse(QuoteComparison.ComparesSpentAndReceivedApart(Read(response)));
        }

        private static void AssertEqualTo(XahauQuote quote, XahauTransactionResponse response)
        {
            IReadOnlyList<string> differences = QuoteComparison.Differences(quote, response);
            Assert.AreEqual(0, differences.Count, string.Join("\n", differences));
        }

        // Each difference is named by what its line begins with.
        private static void AssertDiffers(XahauQuote quote, XahauTransactionResponse response, params string[] members)
        {
            IReadOnlyList<string> differences = QuoteComparison.Differences(quote, response);
            CollectionAssert.AreEquivalent(
                members, differences.Select(one => one[..one.IndexOf(':')]).ToArray(), string.Join("\n", differences));
        }

        // ----- the quote -----

        private sealed class Parts
        {
            public string Result = "tesSUCCESS";
            public List<XahauQuotedAccount> Accounts =
            [
                SenderAccount(),
                new(Maker, false, Xah(50_000_000), Xah(55_000_000), 3, 10),
            ];
            public List<XahauQuotedLine> Lines =
            [
                GatewayLine("-1.000000000000001", "-7.123456789012346"),
                new(Maker, Gateway, "USD",
                    XahauAmount.Issued("USD", Gateway, "100"), XahauAmount.Issued("USD", Gateway, "93.87654321098765")),
                NewLine(null, "3"),
                DeletedLine("2", null),
            ];
            public List<XahauQuotedOffer> Offers = [TakenOffer(), PartOffer()];
            public XahauPlacedOffer? Placed = PlacedOffer();
            public XahauAmount Spent = Xah(5_000_000);
            public XahauAmount Received = Usd("6.123456789012345");
            public List<string> Uncertain = [];

            private QuoteValues Values() => new()
            {
                ForLedger = 10,
                RestsOn = Array.Empty<XahauTransaction>(),
                EngineResult = Result,
                Spent = Result == "tesSUCCESS" ? Spent : null,
                Received = Result == "tesSUCCESS" ? Received : null,
                Accounts = Accounts,
                Lines = Lines,
                Offers = Offers,
                UncertainAccounts = Uncertain,
                After = Market(),
            };

            public XahauOfferQuote Offer()
            {
                OfferCreate offer = new() { Account = Sender, TakerPays = Usd("10.5"), TakerGets = Xah(9_000_000) };
                return Result == "tesSUCCESS"
                    ? new(offer, Values(), Xah(9_000_000), Placed, false)
                    : new(offer, Values());
            }

            public XahauPaymentQuote Payment(bool isDeliveredInFull = true)
                => new(
                    new Payment { Account = Sender, Destination = Maker, Amount = Usd("6.123456789012345") },
                    Values(),
                    isDeliveredInFull);
        }

        private static XahauQuotedAccount SenderAccount(
            long before = 50_000_000, long balance = 44_999_000, uint ownerCount = 2, uint sequence = 6, bool isNew = false)
            => new(Sender, isNew, Xah(before), Xah(balance), ownerCount, sequence);

        // Seen from the gateway, which is the low account: what the sender holds is negative.
        private static XahauQuotedLine GatewayLine(string before, string after)
            => new(Gateway, Sender, "USD",
                XahauAmount.Issued("USD", Sender, before), XahauAmount.Issued("USD", Sender, after));

        private static XahauQuotedLine NewLine(string? before, string after)
            => new(Fresh, Gateway, "USD",
                before is null ? null : XahauAmount.Issued("USD", Gateway, before), XahauAmount.Issued("USD", Gateway, after));

        private static XahauQuotedLine DeletedLine(string before, string? after)
            => new(Gone, Gateway, "USD",
                XahauAmount.Issued("USD", Gateway, before), after is null ? null : XahauAmount.Issued("USD", Gateway, after));

        private static XahauQuotedOffer TakenOffer(string owner = Maker)
            => new(OfferTaken, owner, XahauOfferChange.Taken, null, null, Xah(2_000_000), Usd("2.5"));

        private static XahauQuotedOffer PartOffer(
            long pays = 3_000_000, string gets = "3.376543210987655", long received = 3_000_000, string paid = "3.623456789012345")
            => new(OfferInPart, Maker, XahauOfferChange.TakenInPart, Xah(pays), Usd(gets), Xah(received), Usd(paid));

        private static XahauPlacedOffer PlacedOffer(
            string id = OfferPlaced, string pays = "4.376543210987655", long gets = 4_000_000, ulong quality = Quality)
            => new(id, Usd(pays), Xah(gets), new XahauQuality(quality, XahauIssue.Issued("USD", Gateway), XahauIssue.Native));

        private static XahauAmount Xah(long drops) => XahauAmount.Native(drops);

        private static XahauAmount Usd(string value) => XahauAmount.Issued("USD", Gateway, value);

        private static XahauMarket Market()
        {
            XahauMarketLedger ledger = new(9, Directory, DateTimeOffset.UnixEpoch.AddYears(31));
            XahauMarketRules rules = new(Array.Empty<XahauMarketAmendment>(), Array.Empty<XahauMarketAmendment>());
            EngineRules engine = EngineRules.From(
                AmendmentClasses.All.Where(entry => entry.Class == AmendmentClass.AssumedOn && !entry.Retired)
                    .Select(entry => entry.Id).ToList(),
                Array.Empty<string>());
            MarketState state = new(
                new MarketContext(ledger, rules, engine, 1, 1, Array.Empty<XahauTransaction>()),
                new Dictionary<MarketNeed, XahauLedgerEntry?>(),
                new Dictionary<MarketNeed, LoadedBook>(),
                Array.Empty<MarketNeed>());
            return new XahauMarket(ledger, rules, Array.Empty<XahauTransaction>(), XahauNetwork.Testnet, state);
        }

        // ----- the ledger -----

        private static XahauTransactionResponse OfferResponse() => Read(OfferJson());

        private static XahauTransactionResponse PaymentResponse() => Read(PaymentJson());

        private static XahauTransactionResponse Read(JsonObject response)
            => JsonSerializer.Deserialize<XahauTransactionResponse>(response.ToJsonString(), XahauJsonOptions.Default)!;

        private static JsonObject OfferJson() => new()
        {
            ["TransactionType"] = "OfferCreate",
            ["Account"] = Sender,
            ["Fee"] = "1000",
            ["Sequence"] = 5,
            ["TakerPays"] = Token(Gateway, "10.5"),
            ["TakerGets"] = "9000000",
            ["meta"] = new JsonObject
            {
                ["TransactionResult"] = "tesSUCCESS",
                ["AffectedNodes"] = Changes(
                    new JsonObject
                    {
                        ["CreatedNode"] = new JsonObject
                        {
                            ["LedgerEntryType"] = "Offer",
                            ["LedgerIndex"] = OfferPlaced,
                            ["NewFields"] = new JsonObject
                            {
                                ["Account"] = Sender,
                                ["TakerPays"] = Token(Gateway, "4.376543210987655"),
                                ["TakerGets"] = "4000000",
                                ["BookDirectory"] = Directory,
                            },
                        },
                    }),
            },
        };

        private static JsonObject PaymentJson() => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Sender,
            ["Destination"] = Maker,
            ["Fee"] = "1000",
            ["Sequence"] = 5,
            ["Amount"] = Token(Gateway, "6.123456789012345"),
            ["SendMax"] = "9000000",
            ["meta"] = new JsonObject
            {
                ["TransactionResult"] = "tesSUCCESS",
                ["delivered_amount"] = Token(Gateway, "6.123456789012345"),
                ["AffectedNodes"] = Changes(),
            },
        };

        // What both transactions of these tests change: two accounts, four lines and two offers.
        private static JsonArray Changes(params JsonNode[] more)
        {
            JsonArray nodes = new()
            {
                Modified("AccountRoot", "B1", Root(Sender, "44999000", 2, 6),
                    new JsonObject { ["Balance"] = "50000000", ["OwnerCount"] = 1, ["Sequence"] = 5 }),
                Modified("AccountRoot", "B2", Root(Maker, "55000000", 3, 10),
                    new JsonObject { ["Balance"] = "50000000", ["OwnerCount"] = 4 }),
                Line("ModifiedNode", "C1", Gateway, Sender, "-7.123456789012346", "-1.000000000000001"),
                Line("ModifiedNode", "C2", Maker, Gateway, "93.87654321098765", "100"),
                Line("CreatedNode", "C3", Fresh, Gateway, "3", null),
                Line("DeletedNode", "C4", Gone, Gateway, "0", "2"),
                new JsonObject
                {
                    ["DeletedNode"] = new JsonObject
                    {
                        ["LedgerEntryType"] = "Offer",
                        ["LedgerIndex"] = OfferTaken,
                        ["FinalFields"] = new JsonObject
                        {
                            ["Account"] = Maker, ["TakerPays"] = "0", ["TakerGets"] = Token(Gateway, "0"),
                        },
                        ["PreviousFields"] = new JsonObject
                        {
                            ["TakerPays"] = "2000000", ["TakerGets"] = Token(Gateway, "2.5"),
                        },
                    },
                },
                Modified("Offer", OfferInPart,
                    new JsonObject
                    {
                        ["Account"] = Maker, ["TakerPays"] = "3000000", ["TakerGets"] = Token(Gateway, "3.376543210987655"),
                    },
                    new JsonObject { ["TakerPays"] = "6000000", ["TakerGets"] = Token(Gateway, "7") }),
            };
            foreach (JsonNode node in more)
                nodes.Add(node);
            return nodes;
        }

        private static JsonArray Nodes(JsonObject response) => response["meta"]!["AffectedNodes"]!.AsArray();

        private static void Remove(JsonObject response, string index)
        {
            JsonArray nodes = Nodes(response);
            nodes.Remove(nodes.Single(node => node!.AsObject().Single().Value!["LedgerIndex"]!.GetValue<string>() == index));
        }

        private static JsonObject Modified(string type, string index, JsonObject final, JsonObject previous) => new()
        {
            ["ModifiedNode"] = new JsonObject
            {
                ["LedgerEntryType"] = type,
                ["LedgerIndex"] = index,
                ["FinalFields"] = final,
                ["PreviousFields"] = previous,
            },
        };

        private static JsonObject Root(string account, string balance, int ownerCount, int sequence) => new()
        {
            ["Account"] = account, ["Balance"] = balance, ["OwnerCount"] = ownerCount, ["Sequence"] = sequence,
        };

        private static JsonObject Token(string issuer, string value)
            => new() { ["currency"] = "USD", ["issuer"] = issuer, ["value"] = value };

        private static JsonObject LineFields(string low, string high, string balance) => new()
        {
            ["Balance"] = Token("rrrrrrrrrrrrrrrrrrrrBZbvji", balance),
            ["LowLimit"] = Token(low, "0"),
            ["HighLimit"] = Token(high, "0"),
        };

        private static JsonObject Line(string kind, string index, string low, string high, string balance, string? before)
        {
            JsonObject body = new() { ["LedgerEntryType"] = "RippleState", ["LedgerIndex"] = index };
            body[kind == "CreatedNode" ? "NewFields" : "FinalFields"] = LineFields(low, high, balance);
            if (before is not null)
                body["PreviousFields"] = new JsonObject { ["Balance"] = Token("rrrrrrrrrrrrrrrrrrrrBZbvji", before) };
            return new JsonObject { [kind] = body };
        }
    }
}
