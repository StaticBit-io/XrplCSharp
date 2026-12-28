using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>The programs of <see cref="QuoteSamples"/> as they are compiled, run against the stand.</summary>
    [TestClass]
    public class TestIQuoteSamples
    {
        [TestMethod]
        public async Task TestIQuoteSample_BuyingWithALimitSpendsNoMoreThanTheLimit()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(2);
            (Party maker, Party taker) = (parties[0], parties[1]);
            // 0.25 %: a limit of 10.025 lets the offer give 10, less the margin below.
            await world.IssueAsync(issuer, 1_002_500_000, "USD", (maker, "1"), (taker, "100"));
            // It buys 20 USD at 500000 drops for one.
            await world.DoAsync((maker, Offer(maker, Usd(issuer, "20"), Drops(10_000_000))));
            long before = await BalanceAsync(taker);

            XahauAmount? largest = null;
            await QuoteSamples.BuyWithALimitAsync(
                client, Wallet(client, taker),
                Offer(taker, Drops(6_000_000), Usd(issuer, "12"), OfferCreateFlags.tfSell),
                // 500000 drops for each.
                most =>
                {
                    largest = most;
                    return Offer(taker, Drops((long)(500_000 * Value(most))), most, OfferCreateFlags.tfSell);
                },
                Usd(issuer, "10.025"), AutofillOptions.SignedBy(taker.Key), XahauSubmitOptions.WithoutRecord);

            // 10.025 at the rate is 10, less a part in 10^12 for the rounding of each debit.
            Assert.AreEqual(Usd(issuer, "9.99999999999"), largest, "the most that the offer can give");
            decimal held = await HeldAsync(taker);
            Assert.IsTrue(held is >= 89.975m and < 89.975000001m, $"all but the margin of the limit, no more: {held}");
            long got = await BalanceAsync(taker) - before;
            // 9.99999999999 at 500000 drops for one, rounded down, less the fee that autofill gave the transaction.
            Assert.AreEqual(4_999_999 - await LastFeeAsync(taker), got);
            Assert.AreEqual(0, (await OffersAsync(taker)).Length, "nothing is left to place");
        }

        [TestMethod]
        [DataRow(false, DisplayName = "both old offers are there")]
        [DataRow(true, DisplayName = "one was taken meanwhile")]
        public async Task TestIQuoteSample_ReplacingTwoOffers(bool isTaken)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(2);
            (Party maker, Party taker) = (parties[0], parties[1]);
            await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
            uint[] old = await world.DoAsync(
                (maker, Offer(maker, Usd(issuer, "1"), Drops(400_000))),
                (maker, Offer(maker, Drops(600_000), Usd(issuer, "1"))));
            if (isTaken)
                await world.DoAsync((taker, Offer(taker, Usd(issuer, "1"), Drops(600_000))));

            await QuoteSamples.ReplaceTwoOffersAsync(
                client, Wallet(client, maker),
                Offer(maker, Usd(issuer, "1"), Drops(410_000)), Offer(maker, Drops(590_000), Usd(issuer, "1")),
                old[0], old[1], AutofillOptions.SignedBy(maker.Key), XahauSubmitOptions.WithoutRecord);

            CollectionAssert.AreEquivalent(
                new[] { "1 USD for 410000", "590000 for 1 USD" }, await OffersAsync(maker));
        }

        private static XahauWallet Wallet(XahauClient client, Party party)
            => new(party.Key, client.Network, party.Address);

        private static async Task<long> BalanceAsync(Party party)
            => long.Parse((await XahauStand.AccountAsync(party.Address))["Balance"]!.GetValue<string>());

        // The fee of the last transaction that touched an account.
        private static async Task<long> LastFeeAsync(Party party)
        {
            string last = (await XahauStand.AccountAsync(party.Address))["PreviousTxnID"]!.GetValue<string>();
            JsonObject transaction = await XahauStand.CallAsync("tx", new JsonObject { ["transaction"] = last });
            Assert.AreEqual(party.Address, transaction["Account"]!.GetValue<string>());
            return long.Parse(transaction["Fee"]!.GetValue<string>());
        }

        // What an account holds on its one line.
        private static async Task<decimal> HeldAsync(Party party)
        {
            JsonObject answer = await XahauStand.CallAsync(
                "account_lines", new JsonObject { ["account"] = party.Address, ["ledger_index"] = "validated" });
            return decimal.Parse(
                answer["lines"]!.AsArray().Single()!["balance"]!.GetValue<string>(),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        // Each offer of an account as "what it takes for what it gives".
        private static async Task<string[]> OffersAsync(Party party)
        {
            JsonObject answer = await XahauStand.CallAsync(
                "account_offers", new JsonObject { ["account"] = party.Address, ["ledger_index"] = "validated" });
            static string Amount(JsonNode node) => node is JsonValue drops
                ? drops.GetValue<string>()
                : $"{node["value"]!.GetValue<string>()} {node["currency"]!.GetValue<string>()}";
            return answer["offers"]!.AsArray()
                .Select(offer => $"{Amount(offer!["taker_pays"]!)} for {Amount(offer["taker_gets"]!)}")
                .ToArray();
        }
    }
}
