using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>Quotes that the fee and the reserve decide, against the stand.</summary>
    [TestClass]
    public class TestIQuoteReserve
    {
        [TestMethod]
        public async Task TestIQuote_AFeeAboveTheBalanceIsNotApplied()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await NotAppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party sender = (await world.AccountsAsync(1))[0];
                await world.IssueAsync(issuer, 0, "USD", (sender, "10"));
                return new QuoteScene(
                    // The account has 50 XAH.
                    [(sender, Offer(sender, Drops(1_000_000), Usd(issuer, "1")) with { Fee = Drops(60_000_000) })],
                    [Expect.Offer(null, null)],
                    quotes => { });
            }, "terINSUF_FEE_B");
        }
    }
}
