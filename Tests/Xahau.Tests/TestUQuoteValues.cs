using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;

using Xrpl.AddressCodec;

namespace Xahau.Tests
{
    /// <summary>
    /// The values of a quote that need no engine: the order of amounts and of qualities, the options, and what a caller
    /// can accept. The quotes here are made by hand.
    /// </summary>
    [TestClass]
    public class TestUQuoteValues
    {
        private const string Sender = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Destination = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
        private const string Gateway = "rDCoqEkGfyjCZRi67cVYpUmgR5U2LdcztB";
        private const string UsdHex = "0000000000000000000000005553440000000000";

        // From Fixtures/Responses/rpc/book_offers.json, offers at 89.00000046055106 and 90 drops for one ETX.
        private const string Directory89 = "89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E08561F9E80BD3EFEC2";
        private const string Directory90 = "89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E08561FF973CAFA8000";

        private static readonly XahauIssue Etx = XahauIssue.Issued("ETX", Gateway);

        [TestMethod]
        [DataRow(5L, 40L, DisplayName = "one mantissa, two exponents")]
        [DataRow(99L, 100L, DisplayName = "more digits, smaller exponent")]
        [DataRow(100L, 101L, DisplayName = "one number of digits")]
        [DataRow(0L, 1L)]
        [DataRow(-1L, 0L)]
        [DataRow(-1L, 1L)]
        [DataRow(-100L, -99L)]
        [DataRow(-101L, -100L)]
        [DataRow(99_999_999_999_999_999L, 100_000_000_000_000_000L)]
        public void TestUAmounts_OfXahHaveTheOrderOfTheirDrops(long smaller, long larger)
            => AssertBelow(XahauAmount.Native(smaller), XahauAmount.Native(larger));

        [TestMethod]
        [DataRow("999.9", "1e3")]
        [DataRow("1e-81", "1e-80")]
        [DataRow("1e95", "9999999999999999e80")]
        [DataRow("-1e3", "-999.9")]
        [DataRow("-1e-81", "0")]
        [DataRow("1e-81", "1e95")]
        [DataRow("9999999999999998", "9999999999999999")]
        [DataRow("0", "1e-81")]
        [DataRow("1.000000000000001", "1.000000000000002")]
        public void TestUAmounts_OfATokenHaveTheOrderOfTheirValues(string smaller, string larger)
            => AssertBelow(
                XahauAmount.ReadToken("USD", Gateway, smaller), XahauAmount.ReadToken("USD", Gateway, larger));

        [TestMethod]
        public void TestUAmounts_OfOneCurrencyInTwoSpellingsHaveAnOrder()
            => AssertBelow(XahauAmount.Issued("USD", Gateway, "1"), XahauAmount.Issued(UsdHex, Gateway, "2"));

        [TestMethod]
        public void TestUAmounts_EqualOnesAreNeitherBelowNorAbove()
        {
            (XahauAmount, XahauAmount)[] pairs =
            {
                (XahauAmount.Native(0), XahauAmount.Native(0)),
                (XahauAmount.Issued("USD", Gateway, "1"), XahauAmount.Issued(UsdHex, Gateway, "1.0")),
                (XahauAmount.ReadToken("USD", Gateway, "-0"), XahauAmount.ReadToken(UsdHex, Gateway, "0")),
                (XahauAmount.Issued("USD", Gateway, "-5"), XahauAmount.Issued("USD", Gateway, "-50e-1")),
            };

            foreach ((XahauAmount left, XahauAmount right) in pairs)
            {
                Assert.IsFalse(left < right, $"{left} < {right}");
                Assert.IsFalse(left > right, $"{left} > {right}");
                Assert.IsTrue(left <= right, $"{left} <= {right}");
                Assert.IsTrue(left >= right, $"{left} >= {right}");
            }
        }

        [TestMethod]
        public void TestUAmounts_OfTwoAssetsHaveNoOrder()
        {
            XahauAmount usd = XahauAmount.Issued("USD", Gateway, "1");
            XahauAmount[] others =
            {
                XahauAmount.Issued("USD", Sender, "1"),
                XahauAmount.Issued("EUR", Gateway, "1"),
                XahauAmount.Native(1),
            };

            foreach (XahauAmount other in others)
            {
                foreach (Func<XahauAmount, XahauAmount, bool> compare in Orders())
                {
                    Assert.ThrowsExactly<ArgumentException>(() => compare(usd, other));
                    Assert.ThrowsExactly<ArgumentException>(() => compare(other, usd));
                }
            }
        }

        [TestMethod]
        public void TestUAmounts_ThatAreNotThereAreNotBelowOrAboveAnything()
        {
            XahauAmount one = XahauAmount.Native(1);
            XahauAmount? none = null;

            foreach (Func<XahauAmount, XahauAmount, bool> compare in Orders())
            {
                Assert.ThrowsExactly<ArgumentNullException>(() => compare(none!, one));
                Assert.ThrowsExactly<ArgumentNullException>(() => compare(one, none!));
                Assert.ThrowsExactly<ArgumentNullException>(() => compare(none!, none!));
            }
        }

        [TestMethod]
        public void TestUQuality_IsTheLast16DigitsOfABookDirectory()
        {
            XahauQuality better = XahauQuality.FromBookDirectory(Directory89, XahauIssue.Native, Etx);
            XahauQuality worse = XahauQuality.FromBookDirectory(Directory90.ToLowerInvariant(), XahauIssue.Native, Etx);

            Assert.AreEqual(0x561F9E80BD3EFEC2UL, better.Value);
            Assert.AreEqual(0x561FF973CAFA8000UL, worse.Value);
            Assert.AreEqual(XahauIssue.Native, better.TakerPays);
            Assert.AreEqual(Etx, better.TakerGets);
            Assert.IsTrue(better.IsBetterThan(worse));
            Assert.IsFalse(worse.IsBetterThan(better));
            Assert.IsFalse(better.IsBetterThan(better with { }));
        }

        [TestMethod]
        public void TestUQuality_HasAnOrderInItsOwnBookOnly()
        {
            XahauIssue usd = XahauIssue.Issued("USD", Gateway);
            XahauQuality quality = new(1, usd, Etx);

            Assert.IsTrue(quality.IsBetterThan(new XahauQuality(2, XahauIssue.Issued(UsdHex, Gateway), Etx)));
            foreach (XahauQuality other in new[]
            {
                new XahauQuality(2, Etx, usd),
                new XahauQuality(2, usd, XahauIssue.Native),
                new XahauQuality(2, XahauIssue.Issued("USD", Sender), Etx),
            })
            {
                Assert.ThrowsExactly<ArgumentException>(() => quality.IsBetterThan(other));
                Assert.ThrowsExactly<ArgumentException>(() => other.IsBetterThan(quality));
            }
            Assert.ThrowsExactly<ArgumentNullException>(() => quality.IsBetterThan(null!));
        }

        [TestMethod]
        [DataRow("", DisplayName = "empty")]
        [DataRow("561F9E80BD3EFEC2", DisplayName = "the quality alone")]
        [DataRow("89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E08561F9E80BD3EFECX", DisplayName = "no hex")]
        [DataRow("89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E08 61F9E80BD3EFEC2", DisplayName = "a blank")]
        [DataRow("89DBCB51F72E1604DD244578C05BB07CC925CBB1159B6E080000000000000000", DisplayName = "the base of a book")]
        public void TestUQuality_IsNotReadFromWhatIsNoBookDirectory(string bookDirectory)
            => Assert.ThrowsExactly<ArgumentException>(
                () => XahauQuality.FromBookDirectory(bookDirectory, XahauIssue.Native, Etx));

        [TestMethod]
        public void TestUQuality_IsNotReadFromADirectoryOfOtherAssets()
        {
            XahauIssue usd = XahauIssue.Issued("USD", Gateway);

            foreach ((XahauIssue pays, XahauIssue gets) in new[] { (usd, Etx), (XahauIssue.Native, usd), (Etx, XahauIssue.Native) })
                Assert.ThrowsExactly<ArgumentException>(() => XahauQuality.FromBookDirectory(Directory89, pays, gets));
        }

        [TestMethod]
        public void TestUQuality_IsNeverMadeOfWhatIsNotKnown()
        {
            XahauQuality quality = new(1, XahauIssue.Native, Etx);

            // Zero would be better than every price.
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new XahauQuality(0, XahauIssue.Native, Etx));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => quality with { Value = 0 });
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauQuality(1, null!, Etx));
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauQuality(1, XahauIssue.Native, null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => quality with { TakerGets = null! });
            Assert.ThrowsExactly<ArgumentNullException>(() => quality with { TakerPays = null! });
            Assert.ThrowsExactly<ArgumentNullException>(
                () => XahauQuality.FromBookDirectory(null!, XahauIssue.Native, Etx));
            Assert.ThrowsExactly<ArgumentNullException>(
                () => XahauQuality.FromBookDirectory(Directory89, null!, Etx));
        }

        [TestMethod]
        public void TestUOptions_HaveTheirDefaults()
        {
            XahauMarketOptions options = new();

            Assert.IsNull(options.Ledger);
            Assert.AreEqual(50, options.BookDepth);
            Assert.AreEqual(400, options.MaxBookDepth);
            Assert.AreEqual(4, options.MaxParallelRequests);
            Assert.AreEqual(5_000, options.MaxRequests);
            Assert.AreEqual(0, options.AcceptedAmendments.Count);
            options.CheckDepths();
        }

        [TestMethod]
        public void TestUOptions_OutsideTheirRangeAreRefusedWhenTheyAreSet()
        {
            foreach (int depth in new[] { 0, -1, 401 })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new XahauMarketOptions { BookDepth = depth });
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new XahauMarketOptions { MaxBookDepth = depth });
            }
            foreach (int requests in new[] { 0, 17 })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                    () => new XahauMarketOptions { MaxParallelRequests = requests });
            }
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new XahauMarketOptions { MaxRequests = 0 });
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new XahauMarketOptions() with { BookDepth = 0 });
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauMarketOptions { AcceptedAmendments = null! });

            XahauMarketOptions widest = new()
            {
                BookDepth = 400, MaxBookDepth = 400, MaxParallelRequests = 16, MaxRequests = int.MaxValue,
            };
            XahauMarketOptions narrowest = new()
            {
                BookDepth = 1, MaxBookDepth = 1, MaxParallelRequests = 1, MaxRequests = 1,
            };
            widest.CheckDepths();
            narrowest.CheckDepths();
        }

        [TestMethod]
        public void TestUOptions_TakeNoLedgerByAnotherNameThanValidated()
        {
            Assert.ThrowsExactly<ArgumentException>(
                () => new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Current });
            Assert.ThrowsExactly<ArgumentException>(
                () => new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Closed });

            foreach (XahauLedgerSpecifier? ledger in new[]
            {
                null, XahauLedgerSpecifier.Validated, XahauLedgerSpecifier.Index(5), XahauLedgerSpecifier.Hash(Directory89),
            })
            {
                Assert.AreSame(ledger, new XahauMarketOptions { Ledger = ledger }.Ledger);
            }
        }

        [TestMethod]
        public void TestUOptions_ADepthThatCannotBeDeepenedToIsRefusedWhenItIsUsed()
        {
            // The two are set one after the other, so their relation is not looked at before both are there.
            XahauMarketOptions options = new() { BookDepth = 200, MaxBookDepth = 100 };

            Assert.ThrowsExactly<ArgumentException>(options.CheckDepths);
            Assert.ThrowsExactly<ArgumentException>(new XahauMarketOptions { MaxBookDepth = 49 }.CheckDepths);
        }

        [TestMethod]
        public void TestUOptions_KeepTheIdsThatTheyWereGiven()
        {
            List<string> ids = new() { Directory89 };
            XahauMarketOptions options = new() { AcceptedAmendments = ids };

            ids.Add(Directory90);

            CollectionAssert.AreEqual(new[] { Directory89 }, options.AcceptedAmendments.ToArray());
        }

        [TestMethod]
        public void TestUAccepted_NamesAClassicAddress()
        {
            foreach (Func<string, XahauAccepted> accept in new Func<string, XahauAccepted>[]
            {
                XahauAccepted.RefusalBy, XahauAccepted.ReserveChangeBy,
            })
            {
                Assert.ThrowsExactly<ArgumentNullException>(() => accept(null!));
                Assert.ThrowsExactly<ArgumentException>(() => accept(""));
                Assert.ThrowsExactly<ArgumentException>(() => accept("alice"));
            }
        }

        [TestMethod]
        public void TestUAccepted_TakesAnXAddressForItsAccount()
        {
            string extended = XrplAddressCodec.ClassicAddressToXAddress(Sender, 7, false);
            XahauOfferQuote quote = Offer("tesSUCCESS", Refusal(Sender));

            Assert.AreEqual(XahauAccepted.RefusalBy(Sender), XahauAccepted.RefusalBy(extended));
            Assert.AreSame(quote, quote.RequireExact(XahauAccepted.RefusalBy(extended)));
        }

        [TestMethod]
        public void TestUAccepted_SaysWhatItAccepts()
        {
            Assert.AreEqual($"refusal by the hook of {Sender}", XahauAccepted.RefusalBy(Sender).ToString());
            Assert.AreEqual(
                $"reserve change by the hook of {Sender}", XahauAccepted.ReserveChangeBy(Sender).ToString());
        }

        [TestMethod]
        public void TestUAcceptance_AQuoteWithoutReservationsNeedsNone()
        {
            XahauOfferQuote quote = Offer("tesSUCCESS");

            Assert.AreSame(quote, quote.RequireExact());
            Assert.AreSame(quote, quote.RequireSuccess());
        }

        [TestMethod]
        public void TestUAcceptance_TheRefusalOfTheSenderIsAcceptedForTheSender()
        {
            XahauOfferQuote quote = Offer("tesSUCCESS", Refusal(Sender));

            Assert.AreSame(quote, quote.RequireExact(XahauAccepted.RefusalBy(Sender)));
            Assert.AreSame(quote, quote.RequireSuccess(XahauAccepted.RefusalBy(Sender)));

            XahauQuoteNotExactException refused = Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => quote.RequireExact());
            Assert.AreSame(quote, refused.Quote);
            Assert.AreEqual(XahauReservationKind.HookCanRefuse, refused.Reservations.Single().Kind);
            StringAssert.Contains(refused.Message, Sender);
            Assert.ThrowsExactly<XahauQuoteNotExactException>(() => quote.RequireSuccess());
        }

        [TestMethod]
        public void TestUAcceptance_WhatIsNotAcceptedIsNamed()
        {
            XahauPaymentQuote quote = Payment("tesSUCCESS", Refusal(Sender, Destination));

            XahauQuoteNotExactException refused = Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => quote.RequireExact(XahauAccepted.RefusalBy(Sender)));

            CollectionAssert.AreEqual(new[] { Destination }, refused.Reservations.Single().Accounts.ToArray());
            CollectionAssert.AreEqual(new[] { Sender, Destination }, quote.Reservations.Single().Accounts.ToArray());
            Assert.AreSame(
                quote, quote.RequireExact(XahauAccepted.RefusalBy(Sender), XahauAccepted.RefusalBy(Destination)));
        }

        [TestMethod]
        public void TestUAcceptance_OneKindIsNotTheOther()
        {
            XahauOfferQuote refuse = Offer("tesSUCCESS", Refusal(Sender));
            XahauOfferQuote change = Offer("tesSUCCESS", Reservation(XahauReservationKind.HookCanChangeReserve, Sender));
            XahauOfferQuote both = Offer(
                "tesSUCCESS", Refusal(Sender), Reservation(XahauReservationKind.HookCanChangeReserve, Sender));

            Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => refuse.RequireExact(XahauAccepted.ReserveChangeBy(Sender)));
            Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => change.RequireExact(XahauAccepted.RefusalBy(Sender)));
            Assert.AreSame(change, change.RequireExact(XahauAccepted.ReserveChangeBy(Sender)));
            Assert.AreEqual(
                XahauReservationKind.HookCanChangeReserve,
                Assert.ThrowsExactly<XahauQuoteNotExactException>(
                    () => both.RequireExact(XahauAccepted.RefusalBy(Sender))).Reservations.Single().Kind);
            Assert.AreSame(
                both, both.RequireExact(XahauAccepted.RefusalBy(Sender), XahauAccepted.ReserveChangeBy(Sender)));
        }

        [TestMethod]
        [DataRow(XahauReservationKind.NotEnoughLoaded, null)]
        [DataRow(XahauReservationKind.StateNotExact, "tesSUCCESS")]
        public void TestUAcceptance_SomeReservationsCannotBeAccepted(XahauReservationKind kind, string? result)
        {
            XahauOfferQuote quote = Offer(result, Reservation(kind, Sender));
            XahauAccepted[] everything = { XahauAccepted.RefusalBy(Sender), XahauAccepted.ReserveChangeBy(Sender) };

            Assert.ThrowsExactly<XahauQuoteNotExactException>(() => quote.RequireExact(everything));
            Assert.ThrowsExactly<XahauQuoteNotExactException>(() => quote.RequireSuccess(everything));
        }

        [TestMethod]
        public void TestUAcceptance_AReservationThatNamesNobodyStays()
        {
            XahauOfferQuote quote = Offer("tesSUCCESS", Refusal());

            XahauQuoteNotExactException refused = Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => quote.RequireExact(XahauAccepted.RefusalBy(Sender)));
            Assert.AreEqual("The quote is not exact: HookCanRefuse: Made by a test.", refused.Message);
        }

        [TestMethod]
        public void TestUAcceptance_AReservationKeepsItsAccounts()
        {
            string[] accounts = { Sender };
            XahauReservation reservation = Refusal(accounts);

            accounts[0] = Destination;

            CollectionAssert.AreEqual(new[] { Sender }, reservation.Accounts.ToArray());
        }

        [TestMethod]
        public void TestUAcceptance_AnAccountWithoutAReservationIsNoError()
        {
            XahauOfferQuote quote = Offer("tesSUCCESS");

            Assert.AreSame(quote, quote.RequireSuccess(XahauAccepted.RefusalBy(Destination)));
            Assert.ThrowsExactly<ArgumentNullException>(() => quote.RequireExact((XahauAccepted[])null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => quote.RequireExact(new XahauAccepted[] { null! }));
        }

        [TestMethod]
        public void TestUAcceptance_AFailureIsExactAndNotASuccess()
        {
            XahauOfferQuote quote = Offer("tecKILLED");
            XahauPaymentQuote payment = Payment("tecPATH_DRY");

            Assert.AreSame(quote, quote.RequireExact());
            XahauQuoteNotSuccessfulException failed = Assert.ThrowsExactly<XahauQuoteNotSuccessfulException>(
                () => quote.RequireSuccess());
            Assert.AreSame(quote, failed.Quote);
            Assert.AreEqual("tecKILLED", failed.EngineResult);
            Assert.AreSame(payment, payment.RequireExact());
            XahauQuote untyped = payment;
            Assert.ThrowsExactly<XahauQuoteNotSuccessfulException>(() => untyped.RequireSuccess());
        }

        [TestMethod]
        public void TestUAcceptance_WhatIsNotExactIsSaidBeforeWhatFails()
            => Assert.ThrowsExactly<XahauQuoteNotExactException>(
                () => Offer("tecKILLED", Refusal(Sender)).RequireSuccess());

        [TestMethod]
        [DataRow("tesSUCCESS", true)]
        [DataRow("tecKILLED", true)]
        [DataRow("temBAD_AMOUNT", false)]
        [DataRow("tefPAST_SEQ", false)]
        [DataRow("terPRE_SEQ", false)]
        [DataRow("telINSUF_FEE_P", false)]
        public void TestUQuote_ALedgerTakesSuccessesAndClaimedFailures(string result, bool applied)
            => Assert.AreEqual(applied, Offer(result).IsApplied);

        [TestMethod]
        public void TestUQuote_WithoutAResultHasNothingThatCouldBeTakenForOne()
        {
            XahauOfferQuote quote = Offer(null, Reservation(XahauReservationKind.NotEnoughLoaded, Sender));

            Assert.IsNull(quote.IsApplied);
            Assert.IsNull(quote.Spent);
            Assert.IsNull(quote.Received);
            Assert.IsNull(quote.IsFilled);
            Assert.ThrowsExactly<InvalidOperationException>(() => quote.After);
        }

        [TestMethod]
        public void TestUQuote_WithoutAResultIsNotMadeWithAnythingThatWouldChange()
        {
            QuoteValues notLoaded = Values(null, Reservation(XahauReservationKind.NotEnoughLoaded, Sender));

            AssertRefused(
                () => Make(Values(null)),
                () => Make(notLoaded with { EngineResult = "tecKILLED" }),
                () => Make(notLoaded with { Reservations = new[] { notLoaded.Reservations[0], Refusal(Sender) } }),
                () => Make(notLoaded with { Offers = new[] { Taken() } }),
                () => Make(notLoaded with { Accounts = new[] { Changed() } }),
                () => Make(notLoaded with { Lines = new[] { Line() } }),
                () => Make(notLoaded with { UncertainAccounts = new[] { Sender } }),
                () => Make(notLoaded with { After = Market() }),
                () => Make(notLoaded with { Spent = One }),
                () => Make(Values("tesSUCCESS") with { LoadedPart = new XahauLoadedPart("tesSUCCESS", One, One) }));

            _ = Make(notLoaded with { LoadedPart = new XahauLoadedPart("tesSUCCESS", One, One) });
        }

        [TestMethod]
        public void TestUQuote_ASuccessIsNotMadeWithUnknownAmounts()
        {
            QuoteValues success = Values("tesSUCCESS");

            AssertRefused(
                () => new XahauOfferQuote(Order(), success with { Spent = null }, One, null, false),
                () => new XahauOfferQuote(Order(), success with { Received = null }, One, null, false),
                () => new XahauOfferQuote(Order(), success, null, null, false),
                () => new XahauOfferQuote(Order(), success, One, null, null),
                () => new XahauPaymentQuote(Transfer(), success with { Spent = null }, true),
                () => new XahauPaymentQuote(Transfer(), success with { Received = null }, true),
                () => new XahauPaymentQuote(Transfer(), success, null),
                // A known result is followed by a state.
                () => Make(success with { After = null }),
                () => Make(Values("temBAD_AMOUNT") with { After = null }));

            _ = new XahauOfferQuote(Order(), success, One, Placed(), false);
            _ = new XahauOfferQuote(Order(), success, One, null, true);
            _ = new XahauPaymentQuote(Transfer(), success, false);
        }

        [TestMethod]
        public void TestUQuote_AFailureIsNotMadeWithWhatOnlyASuccessHas()
        {
            QuoteValues failed = Values("tecKILLED");

            AssertRefused(
                () => Make(failed with { Spent = One }),
                () => Make(failed with { Received = One }),
                () => new XahauOfferQuote(Order(), failed, forecastTotal: One),
                () => new XahauOfferQuote(Order(), failed, placed: Placed()),
                () => new XahauOfferQuote(Order(), failed, isFilled: false),
                () => new XahauPaymentQuote(Transfer(), failed, isDeliveredInFull: false));
        }

        [TestMethod]
        public void TestUQuote_AFilledOfferIsNotPlaced()
            => AssertRefused(() => new XahauOfferQuote(Order(), Values("tesSUCCESS"), One, Placed(), true));

        [TestMethod]
        public void TestUQuote_WhatNoLedgerTakesIsNotMadeWithChanges()
        {
            QuoteValues refused = Values("temBAD_AMOUNT");

            AssertRefused(
                () => Make(refused with { Offers = new[] { Taken() } }),
                () => Make(refused with { Accounts = new[] { Changed() } }),
                () => Make(refused with { Lines = new[] { Line() } }));

            // A claimed failure changes the account of the sender.
            _ = Make(Values("tecKILLED") with { Accounts = new[] { Changed() }, Offers = new[] { Taken() } });
        }

        [TestMethod]
        public void TestUQuote_SaysWhatItRestsOn()
        {
            OfferCreate before = Order();
            List<XahauTransaction> applied = new() { before };
            XahauOfferQuote quote = Make(Values("tecKILLED") with { RestsOn = applied });

            applied.Clear();

            Assert.AreSame(before, quote.RestsOn.Single());
            Assert.AreEqual(0, Make(Values("tecKILLED")).RestsOn.Count);
        }

        [TestMethod]
        public void TestUQuote_KeepsItsLists()
        {
            List<XahauReservation> reservations = new() { Refusal(Sender) };
            XahauOfferQuote quote = Offer("tesSUCCESS");
            quote = Make(Values("tesSUCCESS") with { Reservations = reservations });

            reservations.Clear();

            Assert.AreEqual(1, quote.Reservations.Count);
            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<XahauReservation>)quote.Reservations).Clear());
        }

        [TestMethod]
        public void TestULine_IsSeenByEachOfItsTwoAccounts()
        {
            XahauQuotedLine line = new(
                Gateway, Sender, "USD", XahauAmount.Issued("USD", Sender, "-5"), XahauAmount.Issued("USD", Sender, "-7.5"));

            XahauQuotedLine holder = line.SeenBy(Sender);

            Assert.AreEqual(Sender, holder.Account);
            Assert.AreEqual(Gateway, holder.Peer);
            Assert.AreEqual(XahauAmount.Issued("USD", Gateway, "5"), holder.BalanceBefore);
            Assert.AreEqual(XahauAmount.Issued("USD", Gateway, "7.5"), holder.Balance);
            Assert.IsTrue(holder.Balance! > XahauAmount.Issued("USD", Gateway, "7"));
            Assert.AreSame(line, line.SeenBy(Gateway));
            Assert.AreEqual(line, holder.SeenBy(Gateway));
        }

        [TestMethod]
        public void TestULine_SeenByTheOtherKeepsWhatIsNotThereAndWhatIsZero()
        {
            XahauQuotedLine made = new(Gateway, Sender, "USD", null, XahauAmount.Issued("USD", Sender, "0"));
            XahauQuotedLine deleted = new(Gateway, Sender, "USD", XahauAmount.Issued("USD", Sender, "1e-81"), null);

            Assert.IsNull(made.SeenBy(Sender).BalanceBefore);
            Assert.AreEqual("0", made.SeenBy(Sender).Balance!.Value);
            Assert.IsNull(deleted.SeenBy(Sender).Balance);
            Assert.AreEqual(XahauAmount.ReadToken("USD", Gateway, "-1e-81"), deleted.SeenBy(Sender).BalanceBefore);
        }

        [TestMethod]
        public void TestULine_IsSeenByItsOwnAccountsOnly()
        {
            XahauQuotedLine line = Line();

            Assert.ThrowsExactly<ArgumentException>(() => line.SeenBy(Destination));
            Assert.ThrowsExactly<ArgumentNullException>(() => line.SeenBy(null!));
        }

        [TestMethod]
        public void TestULine_HasTheBalancesOfItsOwnToken()
        {
            XahauAmount[] wrong =
            {
                XahauAmount.Issued("USD", Gateway, "1"),
                XahauAmount.Issued("EUR", Sender, "1"),
                XahauAmount.Native(1),
            };

            foreach (XahauAmount balance in wrong)
            {
                AssertRefused(
                    () => new XahauQuotedLine(Gateway, Sender, "USD", balance, null),
                    () => new XahauQuotedLine(Gateway, Sender, "USD", null, balance));
            }
            _ = new XahauQuotedLine(Gateway, Sender, UsdHex, null, XahauAmount.Issued("USD", Sender, "1"));
        }

        private static void AssertBelow(XahauAmount smaller, XahauAmount larger)
        {
            Assert.IsTrue(smaller < larger, $"{smaller} < {larger}");
            Assert.IsTrue(smaller <= larger, $"{smaller} <= {larger}");
            Assert.IsTrue(larger > smaller, $"{larger} > {smaller}");
            Assert.IsTrue(larger >= smaller, $"{larger} >= {smaller}");
            Assert.IsFalse(larger < smaller, $"{larger} < {smaller}");
            Assert.IsFalse(larger <= smaller, $"{larger} <= {smaller}");
            Assert.IsFalse(smaller > larger, $"{smaller} > {larger}");
            Assert.IsFalse(smaller >= larger, $"{smaller} >= {larger}");
        }

        private static Func<XahauAmount, XahauAmount, bool>[] Orders() => new Func<XahauAmount, XahauAmount, bool>[]
        {
            (left, right) => left < right,
            (left, right) => left > right,
            (left, right) => left <= right,
            (left, right) => left >= right,
        };

        private static XahauAmount One => XahauAmount.Native(1);

        private static OfferCreate Order() => new()
        {
            Account = Sender,
            TakerPays = XahauAmount.Issued("ETX", Gateway, "1"),
            TakerGets = XahauAmount.Native(90),
        };

        private static Payment Transfer()
            => new() { Account = Sender, Destination = Destination, Amount = XahauAmount.Native(1) };

        private static XahauReservation Reservation(XahauReservationKind kind, params string[] accounts)
            => new(kind, accounts, "Made by a test.");

        private static XahauReservation Refusal(params string[] accounts)
            => Reservation(XahauReservationKind.HookCanRefuse, accounts);

        private static void AssertRefused(params Func<object>[] makes)
        {
            foreach (Func<object> make in makes)
                Assert.ThrowsExactly<InvalidOperationException>(() => make());
        }

        /// <summary>The values that go with a result: a success has its amounts.</summary>
        private static QuoteValues Values(string? result, params XahauReservation[] reservations) => new()
        {
            ForLedger = 10,
            RestsOn = Array.Empty<XahauTransaction>(),
            EngineResult = result,
            Reservations = reservations,
            Spent = result == "tesSUCCESS" ? One : null,
            Received = result == "tesSUCCESS" ? One : null,
            After = result is null ? null : Market(),
        };

        private static XahauOfferQuote Make(QuoteValues values) => values.EngineResult == "tesSUCCESS"
            ? new(Order(), values, One, null, false)
            : new(Order(), values);

        private static XahauOfferQuote Offer(string? result, params XahauReservation[] reservations)
            => Make(Values(result, reservations));

        private static XahauPaymentQuote Payment(string? result, params XahauReservation[] reservations)
            => new(Transfer(), Values(result, reservations), result == "tesSUCCESS" ? true : null);

        private static XahauPlacedOffer Placed()
            => new(Directory89, One, One, new XahauQuality(1, XahauIssue.Native, Etx));

        private static XahauQuotedOffer Taken()
            => new(Directory89, Destination, XahauOfferChange.Taken, null, null, One, One);

        private static XahauQuotedAccount Changed() => new(Sender, false, One, One, 0, 1);

        private static XahauQuotedLine Line()
            => new(Gateway, Sender, "USD", null, XahauAmount.Issued("USD", Sender, "-1"));

        /// <summary>A market that holds nothing.</summary>
        private static XahauMarket Market()
        {
            XahauMarketLedger ledger = new(9, Directory89, DateTimeOffset.UnixEpoch.AddYears(31));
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
    }
}
