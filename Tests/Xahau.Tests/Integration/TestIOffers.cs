using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Offers made and cancelled with the classes of the library, and what the documentation says about them.</summary>
    [TestClass]
    public class TestIOffers
    {
        [TestMethod]
        public async Task TestIOfferCreate_IsTakenInPartAndInFull()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party taker = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "10");

            // The maker gives 10 USD and wants 10 XAH.
            uint made = await PlaceAsync(client, maker, Offer(maker, Xah(10), Usd(issuer, "10")));

            OfferEntry placed = (await OfferAsync(client, maker, made))!;
            Assert.AreEqual(Xah(10), placed.TakerPays);
            Assert.AreEqual(Usd(issuer, "10"), placed.TakerGets);
            BookOffersResponse book = (await RpcStand.CallAsync<BookOffersResponse>(client, new BookOffersRequest
            {
                TakerPays = XahauIssue.Native,
                TakerGets = XahauIssue.Issued("USD", issuer.Address),
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;
            Assert.AreEqual(placed.Index, book.Offers!.Single().Index);

            uint first = await PlaceAsync(client, taker, Offer(taker, Usd(issuer, "4"), Xah(4)));

            // The taker had no line; the exchange made one.
            Assert.AreEqual(4m, await HeldAsync(client, taker, issuer));
            Assert.IsNull(await OfferAsync(client, taker, first), "All of it was exchanged.");
            OfferEntry rest = (await OfferAsync(client, maker, made))!;
            Assert.AreEqual(Xah(6), rest.TakerPays);
            Assert.AreEqual(Usd(issuer, "6"), rest.TakerGets);

            uint second = await PlaceAsync(client, taker, Offer(taker, Usd(issuer, "12"), Xah(12)));

            Assert.IsNull(await OfferAsync(client, maker, made));
            Assert.AreEqual(10m, await HeldAsync(client, taker, issuer));
            OfferEntry stays = (await OfferAsync(client, taker, second))!;
            Assert.AreEqual(Usd(issuer, "6"), stays.TakerPays);
            Assert.AreEqual(Xah(6), stays.TakerGets);
        }

        [TestMethod]
        public async Task TestIFillOrKillAndImmediateOrCancel_PlaceNothing()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party taker = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "10");
            uint made = await PlaceAsync(client, maker, Offer(maker, Xah(10), Usd(issuer, "10")));
            OfferCreate twice = Offer(taker, Usd(issuer, "20"), Xah(20));
            long before = await DropsAsync(client, taker);

            XahauTransactionResponse killed = (await SendAsync(
                client, taker, twice with { TypeFlags = OfferCreateFlags.tfFillOrKill }, "tecKILLED"))!;

            Assert.IsTrue(killed.Fee!.TryGetDrops(out long fee));
            Assert.AreEqual(before - fee, await DropsAsync(client, taker));
            Assert.AreEqual(Usd(issuer, "10"), (await OfferAsync(client, maker, made))!.TakerGets);

            uint immediate = await PlaceAsync(
                client, taker, twice with { TypeFlags = OfferCreateFlags.tfImmediateOrCancel });

            Assert.AreEqual(10m, await HeldAsync(client, taker, issuer));
            Assert.IsNull(await OfferAsync(client, taker, immediate));
            Assert.IsNull(await OfferAsync(client, maker, made));
            await SendAsync(
                client, taker, twice with { TypeFlags = OfferCreateFlags.tfImmediateOrCancel }, "tecKILLED");
        }

        /// <summary>A price of 1 USD for 1 XAH is taken for a wish of 1 USD for 5 XAH: the two ways to stop.</summary>
        [TestMethod]
        public async Task TestISell_GivesAllAndOtherwiseOnlyWhatIsWantedIsReceived()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party buyer = parties[2];
            using Party seller = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "20");
            await PlaceAsync(client, maker, Offer(maker, Xah(20), Usd(issuer, "20")));
            OfferCreate wish = Offer(buyer, Usd(issuer, "1"), Xah(5)) with { TypeFlags = OfferCreateFlags.tfFillOrKill };

            await SendAsync(client, buyer, wish);
            await SendAsync(client, seller, wish with
            {
                Account = seller.Address,
                TypeFlags = OfferCreateFlags.tfFillOrKill | OfferCreateFlags.tfSell,
            });

            Assert.AreEqual(1m, await HeldAsync(client, buyer, issuer));
            Assert.AreEqual(5m, await HeldAsync(client, seller, issuer));
        }

        [TestMethod]
        public async Task TestIOfferSequence_ReplacesAnOfferAndSaysNothingWhenThereIsNone()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "10");
            long ledgerNow = RpcStand.LedgerNow;
            OfferCreate offer = Offer(maker, Xah(10), Usd(issuer, "10"));
            uint old = await PlaceAsync(client, maker, offer with { Expiration = (uint)(ledgerNow + 3600) });
            Assert.AreEqual((uint)(ledgerNow + 3600), (await OfferAsync(client, maker, old))!.Expiration);

            // A replacement that fails leaves the old offer.
            await SendAsync(client, maker, offer with { OfferSequence = old, Expiration = 1 }, "tecEXPIRED");
            Assert.IsNotNull(await OfferAsync(client, maker, old));

            // Killed, after the node has already cancelled the offer to replace. That one comes back. The sender's own offer that
            // it would have taken is removed all the same.
            XahauAmount half = XahauAmount.Native(500_000);
            uint own = await PlaceAsync(client, maker, offer with { TakerPays = half, TakerGets = Usd(issuer, "1") });
            uint dear = await PlaceAsync(client, maker, offer with { TakerPays = Xah(100), TakerGets = Usd(issuer, "1") });
            await SendAsync(client, maker, new OfferCreate
            {
                Account = maker.Address,
                TakerPays = Usd(issuer, "1"),
                TakerGets = half,
                OfferSequence = dear,
                TypeFlags = OfferCreateFlags.tfFillOrKill,
            }, "tecKILLED");

            Assert.IsNull(await OfferAsync(client, maker, own));
            Assert.IsNotNull(await OfferAsync(client, maker, dear));
            Assert.IsNotNull(await OfferAsync(client, maker, old));
            await SendAsync(client, maker, new OfferCancel { Account = maker.Address, OfferSequence = dear });

            uint second = await PlaceAsync(client, maker, offer with { TakerPays = Xah(11), OfferSequence = old });

            Assert.IsNull(await OfferAsync(client, maker, old));
            Assert.AreEqual(Xah(11), (await OfferAsync(client, maker, second))!.TakerPays);
            Assert.AreEqual(2u, (await AccountAsync(client, maker)).OwnerCount, "The line and one offer.");

            // The one named is gone, and the new offer is placed beside the second.
            uint third = await PlaceAsync(client, maker, offer with { TakerPays = Xah(12), OfferSequence = old });

            Assert.IsNotNull(await OfferAsync(client, maker, second));
            Assert.IsNotNull(await OfferAsync(client, maker, third));

            string id = (await OfferAsync(client, maker, third))!.Index!;
            await PlaceAsync(client, maker, offer with { OfferId = id });

            Assert.IsNull(await OfferAsync(client, maker, third));
        }

        [TestMethod]
        public async Task TestIOfferCancel_RemovesAnOwnOfferOnly()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "10");
            OfferCreate offer = Offer(maker, Xah(10), Usd(issuer, "5"));
            uint first = await PlaceAsync(client, maker, offer);
            uint second = await PlaceAsync(client, maker, offer);
            string id = (await OfferAsync(client, maker, first))!.Index!;

            await SendAsync(client, other, new OfferCancel { Account = other.Address, OfferId = id }, "tecNO_PERMISSION");
            Assert.IsNotNull(await OfferAsync(client, maker, first));
            await SendAsync(client, maker, new OfferCancel { Account = maker.Address, OfferId = id });
            await SendAsync(client, maker, new OfferCancel { Account = maker.Address, OfferSequence = second });

            Assert.IsNull(await OfferAsync(client, maker, first));
            Assert.IsNull(await OfferAsync(client, maker, second));
            // What is not there is no error.
            await SendAsync(client, maker, new OfferCancel { Account = maker.Address, OfferSequence = second });
            await SendAsync(client, maker, new OfferCancel { Account = maker.Address, OfferId = id });
        }

        [TestMethod]
        public async Task TestIPassiveAndTheSendersOwnOffers()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "10");
            await IssueAsync(client, issuer, other, "10");
            uint made = await PlaceAsync(client, maker, Offer(maker, Xah(10), Usd(issuer, "10")));

            uint passive = await PlaceAsync(
                client, other, Offer(other, Usd(issuer, "10"), Xah(10)) with { TypeFlags = OfferCreateFlags.tfPassive });

            Assert.IsNotNull(await OfferAsync(client, maker, made), "The same price is not taken.");
            Assert.IsNotNull(await OfferAsync(client, other, passive));

            // The maker's own offer is in the way of this one and is removed, not taken.
            await SendAsync(client, other, new OfferCancel { Account = other.Address, OfferSequence = passive });
            uint back = await PlaceAsync(client, maker, Offer(maker, Usd(issuer, "1"), Xah(1)));

            Assert.IsNull(await OfferAsync(client, maker, made));
            Assert.IsNotNull(await OfferAsync(client, maker, back));
            Assert.AreEqual(10m, await HeldAsync(client, maker, issuer));
        }

        [TestMethod]
        public async Task TestIOfferCreate_NeedsSomethingToGiveAndTheReserve()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            using Party poor = new(await XahauStand.FundAsync(1_100_000));
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, holder, Offer(holder, Xah(1), Usd(issuer, "1")), "tecUNFUNDED_OFFER");
            await SendAsync(
                client,
                poor,
                Offer(poor, Usd(issuer, "1"), XahauAmount.Native(10_000)),
                "tecINSUF_RESERVE_OFFER");

            Assert.AreEqual(0u, (await AccountAsync(client, poor)).OwnerCount ?? 0);
        }

        /// <summary>The issuer's fee is paid on top, and the tick size moves the price in favour of the sender.</summary>
        [TestMethod]
        public async Task TestITransferRateAndTickSize_ChangeWhatAnOfferCosts()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party taker = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await IssueAsync(client, issuer, maker, "11");
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                TransferRate = 1_010_000_000,
                TickSize = 3,
            });
            uint made = await PlaceAsync(client, maker, Offer(maker, Xah(10), Usd(issuer, "10")));

            await SendAsync(client, taker, Offer(taker, Usd(issuer, "10"), Xah(10)));

            Assert.IsNull(await OfferAsync(client, maker, made));
            Assert.AreEqual(10m, await HeldAsync(client, taker, issuer));
            Assert.AreEqual(0.9m, await HeldAsync(client, maker, issuer));

            // 3 XAH for 1 USD: 0.000000333333... USD for a drop, which three digits make 0.000000334.
            OfferCreate third = Offer(taker, Usd(issuer, "1"), Xah(3));
            uint bought = await PlaceAsync(client, taker, third);
            uint sold = await PlaceAsync(client, taker, third with { TypeFlags = OfferCreateFlags.tfSell });

            OfferEntry buy = (await OfferAsync(client, taker, bought))!;
            Assert.AreEqual(Usd(issuer, "1"), buy.TakerPays);
            Assert.IsTrue(buy.TakerGets!.TryGetDrops(out long drops));
            Assert.IsTrue(drops is > 2_990_000 and < 3_000_000, $"{drops}");
            OfferEntry sell = (await OfferAsync(client, taker, sold))!;
            Assert.AreEqual(Xah(3), sell.TakerGets);
            Assert.AreEqual(Usd(issuer, "1.002"), sell.TakerPays);
        }

        /// <summary>A holder with a line of 100 USD and a balance, from an issuer through whom the token moves on.</summary>
        private static async Task IssueAsync(IXahauClient client, Party issuer, Party holder, string value)
        {
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = holder.Address,
                Amount = Usd(issuer, value),
            });
        }

        private static XahauAmount Xah(long xah) => XahauAmount.Native(xah * 1_000_000);

        private static OfferCreate Offer(Party sender, XahauAmount takerPays, XahauAmount takerGets)
            => new() { Account = sender.Address, TakerPays = takerPays, TakerGets = takerGets };

        /// <summary>Sends an offer that succeeds and gives its number.</summary>
        private static async Task<uint> PlaceAsync(IXahauClient client, Party sender, OfferCreate offer)
            => (await SendAsync(client, sender, offer))!.Sequence!.Value;

        private static Task<OfferEntry?> OfferAsync(IXahauClient client, Party owner, uint sequence)
            => EntryAsync<OfferEntry>(client, XahauLedgerEntrySelector.Offer(owner.Address, sequence));
    }
}
