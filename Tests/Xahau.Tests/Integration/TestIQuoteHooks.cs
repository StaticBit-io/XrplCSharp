using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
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
