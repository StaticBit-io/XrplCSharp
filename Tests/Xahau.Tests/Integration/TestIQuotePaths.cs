using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Wallet;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Paths that the stand finds, quoted, and the one that is chosen sent.</summary>
    [TestClass]
    public class TestIQuotePaths
    {
        // Program 3 as it is. With tfNoRippleDirect only what the node proposes is tried, so what lands has Paths.
        [TestMethod]
        [DataRow(PaymentFlags.None)]
        [DataRow(PaymentFlags.tfNoRippleDirect)]
        public async Task TestIQuotePaths_ThePaymentThatIsChosenDoesWhatItsQuoteSays(PaymentFlags flags)
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party sender = parties[2];
            using Party receiver = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await MarketAsync(client, issuer, maker, receiver);
            long before = await DropsAsync(client, sender);

            XahauWallet wallet = new(sender.Key, client.Network, sender.Address);
            XahauPathQuotes paths = await QuoteSamples.DeliverForTheLeastAsync(
                client, wallet,
                new Payment { Account = sender.Address, Destination = receiver.Address, Amount = Usd(issuer, "2"), TypeFlags = flags },
                XahauAmount.Native(10_000_000), AutofillOptions.SignedBy(sender.Key), XahauSubmitOptions.WithoutRecord)
                .WaitAsync(RpcStand.Limit);

            Assert.AreEqual(0, paths.Unquoted.Count);
            XahauPaymentQuote best = paths.BestFullDelivery!;
            Assert.IsNotNull(best, string.Join(", ", paths.Quotes.Select(quote => quote.EngineResult)));
            // The default path, when it is allowed, and the one way of the node for the one asset that pays.
            Assert.AreEqual(flags == PaymentFlags.None ? 2 : 1, paths.Quotes.Count);
            Assert.AreEqual(flags == PaymentFlags.tfNoRippleDirect, best.Transaction.Paths is not null);
            Assert.IsTrue(paths.Quotes.All(quote => quote.EngineResult == "tesSUCCESS" && quote.Spent == best.Spent));

            Assert.AreEqual(XahauAmount.Native(4_000_000), best.Spent);
            Assert.IsTrue(best.Spent!.TryGetDrops(out long spent));
            Assert.IsTrue(best.Transaction.Fee!.TryGetDrops(out long fee));
            Assert.AreEqual(before - spent - fee, await DropsAsync(client, sender));
            Assert.AreEqual(
                decimal.Parse(best.Received!.Value, CultureInfo.InvariantCulture), await HeldAsync(client, receiver, issuer));
        }

        // The method takes the Fee of the payment for every way. The fee of a node is of the hooks and the memos of a
        // transaction, not of its paths (Transactor.cpp:425-575).
        [TestMethod]
        public async Task TestIQuotePaths_TheFeeOfAPaymentDoesNotGrowWithItsPaths()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party sender = parties[2];
            using Party receiver = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await MarketAsync(client, issuer, maker, receiver);
            Payment without = new()
            {
                Account = sender.Address,
                Destination = receiver.Address,
                Amount = Usd(issuer, "2"),
                SendMax = XahauAmount.Native(10_000_000),
            };
            List<IReadOnlyList<XahauPathStep>> six = new[] { "AAA", "BBB", "CCC", "DDD", "EEE", "FFF" }
                .Select(currency => (IReadOnlyList<XahauPathStep>)new[]
                {
                    XahauPathStep.Create(null, currency, issuer.Address),
                    XahauPathStep.Create(null, "USD", issuer.Address),
                })
                .ToList();

            Payment plain = await client.Autofill(without, AutofillOptions.SignedBy(sender.Key));
            Payment withPaths = await client.Autofill(without with { Paths = six }, AutofillOptions.SignedBy(sender.Key));

            Assert.AreEqual(plain.Fee, withPaths.Fee);
        }

        // A maker sells 100 USD at 2 XAH each to whoever pays XAH, and the receiver takes them.
        private static async Task MarketAsync(IXahauClient client, Party issuer, Party maker, Party receiver)
        {
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            foreach (Party holder in new[] { maker, receiver })
                await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "1000") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = maker.Address, Amount = Usd(issuer, "100") });
            await SendAsync(client, maker, new OfferCreate
            {
                Account = maker.Address,
                TakerPays = XahauAmount.Native(20_000_000),
                TakerGets = Usd(issuer, "10"),
            });
        }
    }
}
