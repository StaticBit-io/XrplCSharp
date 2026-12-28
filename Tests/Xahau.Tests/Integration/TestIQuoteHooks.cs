using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using Xrpl.AddressCodec;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>Quotes of accounts with hooks, against the stand.</summary>
    [TestClass]
    public class TestIQuoteHooks
    {
        private const string Usd40 = "0000000000000000000000005553440000000000";

        [TestMethod]
        public async Task TestIQuote_AHookOfTheSenderThatRejectsIsAnnounced()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? gateway = null;
            Party? seller = null;
            Party? buyer = null;
            string offer = "";

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
                uint made = (await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345")))))[0];
                // After the line, which the hook would refuse.
                await HookFixtures.InstallAsync(taker.Address, world.Secret(taker), HookFixture.Reject);
                (gateway, seller, buyer, offer) = (issuer, maker, taker, Id(maker, made));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "3.000000000000001"), Drops(1_400_000),
                        OfferCreateFlags.tfImmediateOrCancel))],
                    [
                        Expect.Offer(true, Drops(1_263_432), (offer, XahauOfferChange.TakenInPart)) with
                        {
                            // It sells XAH, so what a hook leaves of its reserve decides too.
                            Reservations =
                            [
                                Reservation(XahauReservationKind.HookCanRefuse, taker),
                                Reservation(XahauReservationKind.HookCanChangeReserve, taker),
                            ],
                            Uncertain = [taker.Address],
                        },
                    ],
                    quotes => Assert.AreEqual("tesSUCCESS", quotes[0].EngineResult));
            },
            // What the engine would have done does not happen: nothing of the crossing is in the ledger.
            quote =>
            [
                "EngineResult",
                $"account {seller!.Address}",
                LineName(gateway!, seller!),
                LineName(gateway!, buyer!),
                $"offer {offer}",
                "Spent",
                "Received",
            ],
            (quote, transaction) =>
            {
                Assert.AreEqual("tecHOOK_REJECTED", transaction.Meta!.TransactionResult);
                // The fee and the number are gone, and nothing else.
                AffectedNode root = transaction.Meta.AffectedNodes!.Single(node => node.LedgerEntryTypeName == "AccountRoot"
                    && node.FinalFields!.Json.GetProperty("Account").GetString() == buyer!.Address);
                long before = long.Parse(root.PreviousFields!.Json.GetProperty("Balance").GetString()!);
                long after = long.Parse(root.FinalFields!.Json.GetProperty("Balance").GetString()!);
                Assert.AreEqual(FeeDrops, before - after);
            });
        }

        [TestMethod]
        public async Task TestIQuote_AHookThatAcceptsIsAnnouncedAndChangesNothing()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party sender, Party destination) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "1"), (sender, "10"), (destination, "1"));
                // It buys 8 USD at 500000 drops for one.
                uint made = (await world.DoAsync((maker, Offer(maker, Usd(issuer, "8"), Drops(4_000_000)))))[0];
                // After the lines and the offer: from here the hooks see what comes.
                await HookFixtures.InstallAsync(sender.Address, world.Secret(sender), HookFixture.Accept);
                await HookFixtures.InstallAsync(destination.Address, world.Secret(destination), HookFixture.Accept);

                return new QuoteScene(
                    [
                        // It sells a token and places nothing: no hook can change what it rests on.
                        (sender, Offer(sender, Drops(1_000_000), Usd(issuer, "2"), OfferCreateFlags.tfImmediateOrCancel)),
                        (sender, Pay(sender, destination, Usd(issuer, "3"))),
                    ],
                    [
                        Expect.Offer(true, Usd(issuer, "2"), (Id(maker, made), XahauOfferChange.TakenInPart)) with
                        {
                            Reservations = [Reservation(XahauReservationKind.HookCanRefuse, sender)],
                            Uncertain = [sender.Address],
                        },
                        Expect.Payment(true) with
                        {
                            Reservations =
                            [
                                Reservation(XahauReservationKind.HookCanRefuse, sender, destination),
                                // It follows a transaction that the hook could have refused.
                                Reservation(XahauReservationKind.StateNotExact, sender),
                            ],
                            Uncertain = [sender.Address, destination.Address],
                        },
                    ],
                    quotes => { });
            });
        }

        [TestMethod]
        [DataRow(true, DisplayName = "of the sender")]
        [DataRow(false, DisplayName = "of the destination")]
        public async Task TestIQuote_AHookThatRejectsAPaymentIsAnnounced(bool isSender)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? gateway = null;
            Party? from = null;
            Party? to = null;

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party sender, Party destination) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (sender, "10"), (destination, "1"));
                Party hooked = isSender ? sender : destination;
                await HookFixtures.InstallAsync(hooked.Address, world.Secret(hooked), HookFixture.Reject);
                (gateway, from, to) = (issuer, sender, destination);

                return new QuoteScene(
                    [(sender, Pay(sender, destination, Usd(issuer, "3")))],
                    [
                        Expect.Payment(true) with
                        {
                            Reservations = [Reservation(XahauReservationKind.HookCanRefuse, hooked)],
                            Uncertain = [hooked.Address],
                        },
                    ],
                    quotes => Assert.AreEqual("tesSUCCESS", quotes[0].EngineResult));
            },
            quote => ["EngineResult", LineName(gateway!, from!), LineName(gateway!, to!), "Spent", "Received"],
            (quote, transaction) => Assert.AreEqual("tecHOOK_REJECTED", transaction.Meta!.TransactionResult));
        }

        [TestMethod]
        public async Task TestIQuote_AHookThatWritesStateChangesWhatASenderNearItsReserveSpends()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? gateway = null;
            Party? seller = null;
            Party? buyer = null;
            string offer = "";

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
                // 500000 drops for one.
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(4_000_000), Usd(issuer, "8")))))[0];
                // Only for offers, so that the payment below does not have to carry the key.
                await HookFixtures.InstallAsync(
                    taker.Address, world.Secret(taker),
                    HookFixtures.Create(HookFixture.State, HookMask.RunOn(XahauTransactionType.OfferCreate)));
                // The line and the hook.
                Assert.AreEqual(2u, await world.OwnerCountAsync(taker));
                await world.LeaveAsync(taker, FeeDrops + Reserve(2) + 1_000_000, sink);
                (gateway, seller, buyer, offer) = (issuer, maker, taker, Id(maker, made));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel)
                            with
                            {
                                HookParameters =
                                [
                                    new HookParameter { HookParameterName = "4B", HookParameterValue = "01" },
                                ],
                            }),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (offer, XahauOfferChange.TakenInPart)) with
                        {
                            Reservations =
                            [
                                Reservation(XahauReservationKind.HookCanRefuse, taker),
                                Reservation(XahauReservationKind.HookCanChangeReserve, taker),
                            ],
                            Uncertain = [taker.Address],
                        },
                    ],
                    quotes => Assert.AreEqual("tesSUCCESS", quotes[0].EngineResult));
            },
            quote =>
            [
                $"account {seller!.Address} Balance",
                LineName(gateway!, seller!) + " Balance",
                LineName(gateway!, buyer!) + " Balance",
                $"offer {offer} TakerPays", $"offer {offer} TakerGets", $"offer {offer} Paid", $"offer {offer} Received",
                "Spent",
                "Received",
            ],
            // The entry raises the reserve by 200000 drops, which the taker then does not have to sell.
            (quote, transaction) =>
            {
                Assert.AreEqual("tesSUCCESS", transaction.Meta!.TransactionResult);
                (JsonElement before, JsonElement after) = Root(transaction, buyer!);
                Assert.AreEqual(800_000, BalanceIn(before) - BalanceIn(after) - FeeDrops);
                Assert.AreEqual(3u, after.GetProperty("OwnerCount").GetUInt32());
            });
        }

        // Every way in which a position can say that it does not run: the masks of the direction on the installation, its
        // HookOn, those of the definition, and the definition's HookOn. Each hook refuses whatever it runs on.
        [TestMethod]
        public async Task TestIQuote_HooksThatDoNotListenAreNotAnnounced()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            HookMask all = HookMask.RunOnAllExcept(XahauTransactionType.SetHook);
            // Neither an offer nor a payment.
            HookMask none = HookMask.RunOn(XahauTransactionType.Invoke);
            // Codes of their own: the first to create a code decides the triggers of its definition.
            HookFixture installedByDirection = HookFixture.RejectAs("refused by mask n. 1");
            HookFixture installedHookOn = HookFixture.RejectAs("refused by mask n. 2");
            HookFixture definedForSender = HookFixture.RejectAs("refused by mask n. 3");
            HookFixture definedForDestination = HookFixture.RejectAs("refused by mask n. 4");
            HookFixture definedHookOn = HookFixture.RejectAs("refused by mask n. 5");

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4);
                (Party maker, Party sender, Party destination, Party creator) =
                    (parties[0], parties[1], parties[2], parties[3]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "1"), (sender, "10"), (destination, "1"));
                uint made = (await world.DoAsync((maker, Offer(maker, Usd(issuer, "8"), Drops(4_000_000)))))[0];

                // These two definitions listen to everything, so that only the installation keeps them quiet.
                await HookFixtures.InstallAsync(
                    creator.Address, world.Secret(creator),
                    HookFixtures.Create(installedByDirection, all), HookFixtures.Create(installedHookOn, all));
                await HookFixtures.InstallAsync(
                    sender.Address, world.Secret(sender),
                    HookOperation.Install(
                        HookHashes.OfCode(installedByDirection.Code), HookTriggers.ByDirection(all, none)),
                    HookOperation.Install(HookHashes.OfCode(installedHookOn.Code), none),
                    HookFixtures.Create(definedForSender, HookTriggers.ByDirection(all, none)),
                    HookFixtures.Create(definedHookOn, none));
                await HookFixtures.InstallAsync(
                    destination.Address, world.Secret(destination),
                    HookOperation.Install(
                        HookHashes.OfCode(installedByDirection.Code), HookTriggers.ByDirection(none, all)),
                    HookOperation.Install(HookHashes.OfCode(installedHookOn.Code), none),
                    HookFixtures.Create(definedForDestination, HookTriggers.ByDirection(none, all)),
                    HookOperation.Install(HookHashes.OfCode(definedHookOn.Code)));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Drops(1_000_000), Usd(issuer, "2"), OfferCreateFlags.tfImmediateOrCancel)),
                        (sender, Pay(sender, destination, Usd(issuer, "3"))),
                    ],
                    [
                        Expect.Offer(true, Usd(issuer, "2"), (Id(maker, made), XahauOfferChange.TakenInPart)),
                        Expect.Payment(true),
                    ],
                    quotes => { });
            });
        }

        // The root of an account before and after a transaction.
        private static (JsonElement Before, JsonElement After) Root(XahauTransactionResponse transaction, Party party)
        {
            AffectedNode node = transaction.Meta!.AffectedNodes!.Single(one => one.LedgerEntryTypeName == "AccountRoot"
                && one.FinalFields!.Json.GetProperty("Account").GetString() == party.Address);
            return (node.PreviousFields!.Json, node.FinalFields!.Json);
        }

        private static long BalanceIn(JsonElement root) => long.Parse(root.GetProperty("Balance").GetString()!);

        // As the comparison names a line: the low account first, which is the one with the smaller id.
        private static string LineName(Party one, Party two)
        {
            Party[] ordered = new[] { one, two }
                .OrderBy(party => Convert.ToHexString(XrplCodec.DecodeAccountID(party.Address)), StringComparer.Ordinal)
                .ToArray();
            return $"line {ordered[0].Address} {ordered[1].Address} {Usd40}";
        }
    }
}
