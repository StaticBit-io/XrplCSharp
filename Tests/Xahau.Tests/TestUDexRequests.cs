using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>The classes for offers and oracles. What holds for every class is in <see cref="TestURequestClasses"/>.</summary>
    [TestClass]
    public class TestUDexRequests
    {
        private const string One = WalletTransactions.One;
        private const string Hash = WalletTransactions.Hash;
        /// <summary>A currency code of 20 bytes that is not three characters.</summary>
        private const string LongCode = "4C4F4E47434F4445000000000000000000000000";
        /// <summary>The currency that a node prints as "1".</summary>
        private const string NoCurrency = "0000000000000000000000000000000000000001";
        private const uint Updated = 1_800_000_000;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);
        private static readonly string Sender = Key.DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new OfferCreate { Account = Sender, TakerPays = Usd("25"), TakerGets = XahauAmount.Native(100_000_000) },
            new OfferCreate
            {
                Account = Sender,
                TakerPays = XahauAmount.Native(1),
                TakerGets = XahauAmount.Issued(LongCode, One, "5"),
                Expiration = 900_000_000,
                OfferSequence = 4,
                TypeFlags = OfferCreateFlags.tfSell | OfferCreateFlags.tfPassive | OfferCreateFlags.tfFillOrKill,
            },
            new OfferCreate { Account = Sender, TakerPays = Usd("1"), TakerGets = XahauAmount.Native(2), OfferId = Hash },
            new OfferCancel { Account = Sender, OfferSequence = 4 },
            new OfferCancel { Account = Sender, OfferId = Hash },
            new OracleSet
            {
                Account = Sender,
                OracleDocumentId = 0,
                ProviderText = "provider",
                URIText = "https://example.com",
                AssetClassText = "currency",
                LastUpdateTime = Updated,
                PriceDataSeries =
                [
                    Price("XAH", "USD", 740, 3),
                    Price("XRP", NoCurrency, ulong.MaxValue, null),
                    Price(LongCode, "XAH", 1, 20),
                ],
            },
            new OracleSet
            {
                Account = Sender,
                OracleDocumentId = uint.MaxValue,
                LastUpdateTime = Updated,
                PriceDataSeries = [Price("USD", "EUR", null, null)],
            },
            new OracleDelete { Account = Sender, OracleDocumentId = 0 },
        ];

        private static XahauAmount Usd(string value) => XahauAmount.Issued("USD", One, value);

        private static PriceData Price(string baseAsset, string quoteAsset, ulong? price, byte? scale)
            => new() { BaseAsset = baseAsset, QuoteAsset = quoteAsset, AssetPrice = price, Scale = scale };

        private static OfferCreate Offer()
            => new() { Account = Sender, TakerPays = Usd("25"), TakerGets = XahauAmount.Native(100) };

        private static OracleSet Oracle(params PriceData[] prices)
            => new() { Account = Sender, OracleDocumentId = 1, LastUpdateTime = Updated, PriceDataSeries = prices };

        [TestMethod]
        public void TestUOffer_HasTheJsonOfTheNode()
        {
            OfferCreate offer = Offer() with { TypeFlags = OfferCreateFlags.tfImmediateOrCancel, OfferSequence = 3 };

            Assert.IsTrue(
                JsonNode.DeepEquals(
                    JsonNode.Parse($$$"""
                        {"TransactionType":"OfferCreate","Account":"{{{Sender}}}",
                         "TakerPays":{"currency":"USD","issuer":"{{{One}}}","value":"25"},"TakerGets":"100",
                         "OfferSequence":3,"Flags":131072}
                        """),
                    offer.ToJson()),
                offer.ToString());
        }

        [TestMethod]
        public void TestUOracle_HasTheJsonOfTheNode()
        {
            OracleSet oracle = Oracle(Price("XAH", "USD", 255, 2), Price("1", LongCode, null, null));

            Assert.IsTrue(
                JsonNode.DeepEquals(
                    JsonNode.Parse($$$"""
                        {"TransactionType":"OracleSet","Account":"{{{Sender}}}","OracleDocumentID":1,"LastUpdateTime":1800000000,
                         "PriceDataSeries":[
                             {"PriceData":{"BaseAsset":"XAH","QuoteAsset":"USD","AssetPrice":"ff","Scale":2}},
                             {"PriceData":{"BaseAsset":"1","QuoteAsset":"{{{LongCode}}}"}}]}
                        """),
                    oracle.ToJson()),
                oracle.ToString());
        }

        /// <summary>
        /// Currencies go into the bytes and come back as they were. The exception is "1", as a node prints 0x00..01: it is taken,
        /// and the bytes are read back as hex.
        /// </summary>
        [TestMethod]
        public void TestUAssets_AreAnyCurrencyCode()
        {
            OracleSet oracle = Oracle(Price("1", LongCode, 5, null), Price("XAH", "XRP", 5, null));

            XahauSignature signed = Wallet.Sign(
                oracle with { NetworkId = 21337, Sequence = 7, Fee = XahauAmount.Native(12) });
            OracleSetResponse read = (OracleSetResponse)JsonSerializer.Deserialize<XahauTransactionResponse>(
                new JsonObject { ["tx_blob"] = signed.Blob }.ToJsonString(), XahauJsonOptions.Default)!;

            Assert.AreEqual(NoCurrency, read.PriceDataSeries![0].BaseAsset);
            Assert.AreEqual(LongCode, read.PriceDataSeries[0].QuoteAsset);
            Assert.AreEqual("XAH", read.PriceDataSeries[1].BaseAsset);
            Assert.AreEqual("XRP", read.PriceDataSeries[1].QuoteAsset);
        }

        [TestMethod]
        public void TestUTexts_BecomeHexAndBack()
        {
            OracleSet oracle = Oracle() with { ProviderText = "p", URIText = "u", AssetClassText = "currency" };

            Assert.AreEqual("70", oracle.Provider);
            Assert.AreEqual("75", oracle.URI);
            Assert.AreEqual("63757272656E6379", oracle.AssetClass);
            Assert.AreEqual("p", oracle.ProviderText);
            Assert.AreEqual("u", oracle.URIText);
            Assert.AreEqual("currency", oracle.AssetClassText);
            OracleSet cleared = oracle with { ProviderText = null, URIText = null, AssetClassText = null };
            Assert.IsNull(cleared.Provider);
            Assert.IsNull(cleared.URI);
            Assert.IsNull(cleared.AssetClass);
            Assert.Throws<ArgumentException>(() => oracle with { URIText = "\uD800" });
        }

        /// <summary>One mistake for each type: the classes let it pass, and the rules of the wallet find it.</summary>
        [TestMethod]
        public void TestUMistakes_AreFoundByTheRulesOfTheWallet()
        {
            AssertRefused(
                Offer() with { TypeFlags = OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfFillOrKill },
                XahauRefusalReason.Rule,
                "Flags");
            AssertRefused(Offer() with { TakerPays = XahauAmount.Native(5) }, XahauRefusalReason.Rule, "TakerGets");
            AssertRefused(Offer() with { Expiration = 0 }, XahauRefusalReason.Rule, "Expiration");
            AssertRefused(new OfferCancel { Account = Sender }, XahauRefusalReason.Rule, "OfferSequence");
            AssertRefused(new OfferCancel { Account = Sender, OfferSequence = 0 }, XahauRefusalReason.Rule, "OfferSequence");
            AssertRefused(Oracle(), XahauRefusalReason.Rule, "PriceDataSeries");
            AssertRefused(
                Oracle(Price("XAH", "USD", null, 2)), XahauRefusalReason.Rule, "PriceDataSeries[0].PriceData.Scale");
            AssertRefused(
                Oracle(Price("XAH", "XAH", 1, null)), XahauRefusalReason.Rule, "PriceDataSeries[0].PriceData.QuoteAsset");
            AssertRefused(
                Oracle(Price("XAH", "USD", 1, null)) with { LastUpdateTime = 800_000_000 },
                XahauRefusalReason.Rule,
                "LastUpdateTime");
        }

        private static void AssertRefused(XahauTransaction transaction, XahauRefusalReason reason, string path)
        {
            XahauTransactionException found = Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Check(transaction, XahauNetwork.Mainnet));
            Assert.AreEqual(path, found.Path, found.Message);
            Assert.AreEqual(reason, found.Reason, found.Message);
        }
    }
}
