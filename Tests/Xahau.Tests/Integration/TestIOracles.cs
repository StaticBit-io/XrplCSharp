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
    /// <summary>Price oracles made and removed with the classes of the library.</summary>
    [TestClass]
    public class TestIOracles
    {
        [TestMethod]
        public async Task TestIOracleSet_KeepsThePricesThatAreGiven()
        {
            using Party publisher = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            uint time = await CloseTimeAsync(client);
            OracleSet create = new()
            {
                Account = publisher.Address,
                OracleDocumentId = 7,
                ProviderText = "provider",
                URIText = "https://example.com",
                AssetClassText = "currency",
                LastUpdateTime = time,
                PriceDataSeries = [Price("XAH", "USD", 740, 3), Price("XAH", "EUR", 68, 2)],
            };

            await SendAsync(client, publisher, create);

            OracleEntry oracle = (await OracleAsync(client, publisher, 7))!;
            Assert.AreEqual(create.Provider, oracle.Provider);
            Assert.AreEqual(create.URI, oracle.URI);
            Assert.AreEqual(create.AssetClass, oracle.AssetClass);
            Assert.AreEqual(time, oracle.LastUpdateTime);
            Assert.AreEqual(740ul, PriceOf(oracle, "USD").AssetPrice);
            Assert.AreEqual((byte)3, PriceOf(oracle, "USD").Scale);
            Assert.AreEqual(1u, (await AccountAsync(client, publisher)).OwnerCount);

            OracleSet update = new()
            {
                Account = publisher.Address,
                OracleDocumentId = 7,
                LastUpdateTime = time,
                PriceDataSeries = [Price("XAH", "USD", 750, null)],
            };
            await SendAsync(client, publisher, update, "tecINVALID_UPDATE_TIME");
            await SendAsync(client, publisher, update with { LastUpdateTime = time + 1 });

            oracle = (await OracleAsync(client, publisher, 7))!;
            Assert.AreEqual(750ul, PriceOf(oracle, "USD").AssetPrice);
            Assert.IsNull(PriceOf(oracle, "USD").Scale, "A scale that is not given again is gone.");
            Assert.IsNull(PriceOf(oracle, "EUR").AssetPrice, "A pair that is left out has no price any more.");
            Assert.AreEqual(create.URI, oracle.URI);

            await SendAsync(client, publisher, update with
            {
                LastUpdateTime = time + 2,
                PriceDataSeries = [Price("XAH", "EUR", null, null), Price("XAH", "USD", 751, 3)],
            });
            Assert.AreEqual("USD", (await OracleAsync(client, publisher, 7))!.PriceDataSeries!.Single().QuoteAsset);
            await SendAsync(client, publisher, update with
            {
                LastUpdateTime = time + 3,
                PriceDataSeries = [Price("XAH", "EUR", null, null)],
            }, "tecTOKEN_PAIR_NOT_FOUND");

            // Six pairs take two reserves.
            await SendAsync(client, publisher, update with
            {
                LastUpdateTime = time + 4,
                PriceDataSeries = [.. new[] { "USD", "EUR", "GBP", "JPY", "CHF", "CNY" }
                    .Select(currency => Price("XAH", currency, 1, null))],
            });
            Assert.AreEqual(6, (await OracleAsync(client, publisher, 7))!.PriceDataSeries!.Count);
            Assert.AreEqual(2u, (await AccountAsync(client, publisher)).OwnerCount);

            // The six that are not named stay and count.
            await SendAsync(client, publisher, update with
            {
                LastUpdateTime = time + 5,
                PriceDataSeries = [.. new[] { "AUD", "CAD", "NZD", "SEK", "NOK" }
                    .Select(currency => Price("XAH", currency, 1, null))],
            }, "tecARRAY_TOO_LARGE");
            await SendAsync(client, publisher, update with
            {
                LastUpdateTime = time + 6,
                PriceDataSeries = [.. new[] { "USD", "EUR", "GBP", "JPY", "CHF", "CNY" }
                    .Select(currency => Price("XAH", currency, null, null))],
            }, "tecARRAY_EMPTY");

            // An account with 1.1 XAH has no owner reserve.
            using Party poor = new(await XahauStand.FundAsync(1_100_000));
            await SendAsync(
                client, poor, create with { Account = poor.Address, LastUpdateTime = await CloseTimeAsync(client) },
                "tecINSUFFICIENT_RESERVE");
        }

        [TestMethod]
        public async Task TestIOracleDelete_RemovesTheOracleAndFreesTheReserve()
        {
            using Party publisher = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, publisher, new OracleSet
            {
                Account = publisher.Address,
                OracleDocumentId = 1,
                ProviderText = "provider",
                AssetClassText = "currency",
                LastUpdateTime = await CloseTimeAsync(client),
                PriceDataSeries = [Price("XAH", "USD", 1, null)],
            });
            OracleDelete delete = new() { Account = publisher.Address, OracleDocumentId = 1 };

            await SendAsync(client, publisher, delete);

            Assert.IsNull(await OracleAsync(client, publisher, 1));
            Assert.AreEqual(0u, (await AccountAsync(client, publisher)).OwnerCount ?? 0);
            await SendAsync(client, publisher, delete, "tecNO_ENTRY");
        }

        private static PriceData Price(string baseAsset, string quoteAsset, ulong? price, byte? scale)
            => new() { BaseAsset = baseAsset, QuoteAsset = quoteAsset, AssetPrice = price, Scale = scale };

        private static PriceData PriceOf(OracleEntry oracle, string quoteAsset)
            => oracle.PriceDataSeries!.Single(price => price.QuoteAsset == quoteAsset);

        /// <summary>The close time of the last validated ledger as Unix time, which is what an oracle counts.</summary>
        private static async Task<uint> CloseTimeAsync(IXahauClient client)
        {
            LedgerResponse ledger = (await RpcStand.CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated })).Result;
            return checked(ledger.Ledger!.CloseTime!.Value + 946_684_800);
        }

        private static Task<OracleEntry?> OracleAsync(IXahauClient client, Party owner, uint id)
            => EntryAsync<OracleEntry>(client, XahauLedgerEntrySelector.Oracle(owner.Address, id));
    }
}
