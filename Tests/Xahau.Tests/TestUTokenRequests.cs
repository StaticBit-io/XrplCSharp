using System;
using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>
    /// The classes for <c>Remit</c>, <c>Invoke</c> and URI tokens. What holds for every class is in
    /// <see cref="TestURequestClasses"/>.
    /// </summary>
    [TestClass]
    public class TestUTokenRequests
    {
        private const string One = WalletTransactions.One;
        private const string Two = WalletTransactions.Two;
        private const string Hash = WalletTransactions.Hash;

        private static readonly string Sender = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519").DerivedAddress;

        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> Samples =
        [
            new Remit
            {
                Account = Sender,
                Destination = One,
                Amounts =
                [
                    new AmountEntry { Amount = XahauAmount.Native(5) },
                    new AmountEntry { Amount = XahauAmount.Issued("USD", Two, "1.5") },
                ],
                URITokenIds = [Hash],
                MintURIToken = new MintURIToken
                {
                    URIText = "ipfs://a",
                    Digest = Hash,
                    EntryFlags = URITokenMintFlags.tfBurnable,
                },
                InvoiceId = Hash,
                DestinationTag = 0,
                Blob = "AB",
                Inform = Two,
            },
            new Invoke { Account = Sender },
            new Invoke { Account = Sender, Destination = One, DestinationTag = 0, InvoiceId = Hash, Blob = "AB", Flags = 5 },
            new URITokenMint { Account = Sender, URI = URITokenMint.UriFromText("ipfs://a") },
            new URITokenMint
            {
                Account = Sender,
                URI = "61",
                Digest = Hash,
                Amount = XahauAmount.Native(0),
                Destination = One,
                TypeFlags = URITokenMintFlags.tfBurnable,
            },
            new URITokenBurn { Account = Sender, URITokenId = Hash },
            new URITokenBuy { Account = Sender, URITokenId = Hash, Amount = XahauAmount.Native(0) },
            new URITokenCreateSellOffer
            {
                Account = Sender,
                URITokenId = Hash,
                Amount = XahauAmount.Issued("USD", Two, "1.5"),
                Destination = One,
            },
            new URITokenCreateSellOffer { Account = Sender, URITokenId = Hash, Amount = XahauAmount.Native(5), Destination = null },
            new URITokenCancelSellOffer { Account = Sender, URITokenId = Hash },
        ];

        /// <summary>One mistake for each type: the classes let it pass, and the rules of the wallet find it.</summary>
        [TestMethod]
        public void TestUMistakes_AreFoundByTheRulesOfTheWallet()
        {
            AssertRefused(
                new Remit
                {
                    Account = Sender,
                    Destination = One,
                    Amounts =
                    [
                        new AmountEntry { Amount = XahauAmount.Native(5) },
                        new AmountEntry { Amount = XahauAmount.Native(6) },
                    ],
                },
                XahauRefusalReason.Rule,
                "Amounts[1].AmountEntry.Amount");
            AssertRefused(new Invoke { Account = Sender, Blob = new string('0', (128 * 1024 + 1) * 2) }, XahauRefusalReason.Rule, "Blob");
            AssertRefused(new URITokenMint { Account = Sender, URI = "61", Destination = One }, XahauRefusalReason.Rule, "Destination");
            AssertRefused(new URITokenBurn { Account = Sender, URITokenId = "AB" }, XahauRefusalReason.Value, "URITokenID");
            AssertRefused(
                new URITokenBuy { Account = Sender, URITokenId = Hash, Amount = XahauAmount.Native(-1) },
                XahauRefusalReason.Rule,
                "Amount");
            AssertRefused(
                new URITokenCreateSellOffer
                {
                    Account = Sender,
                    URITokenId = Hash,
                    Amount = XahauAmount.Native(0),
                    Destination = null,
                },
                XahauRefusalReason.Rule,
                "Amount");
            AssertRefused(new URITokenCancelSellOffer { Account = Sender, URITokenId = "AB" }, XahauRefusalReason.Value, "URITokenID");
        }

        /// <summary>
        /// The node takes this flag in a minted token and writes it there, and then the issuer cannot burn the token. See
        /// <c>TestIRemit</c>.
        /// </summary>
        [TestMethod]
        public void TestURemit_TakesNoFlagThatWouldKeepTheIssuerFromBurning()
            => AssertRefused(
                new Remit
                {
                    Account = Sender,
                    Destination = One,
                    MintURIToken = new MintURIToken { URI = "61", Flags = 0x80000001 },
                },
                XahauRefusalReason.Rule,
                "MintURIToken.Flags");

        [TestMethod]
        public void TestUUriTexts_BecomeHexAndBack()
        {
            Assert.AreEqual("C3A9", URITokenMint.UriFromText("\u00E9"));
            Assert.AreEqual("\u00E9", new URITokenMint { Account = Sender, URI = "C3A9" }.URIText);
            Assert.IsNull(new URITokenMint { Account = Sender, URI = "FF" }.URIText);
            Assert.ThrowsExactly<ArgumentNullException>(() => URITokenMint.UriFromText(null!));
            Assert.Throws<ArgumentException>(() => URITokenMint.UriFromText("\uD800"));
            URITokenMint changed = new URITokenMint { Account = Sender, URI = "61" } with { URIText = "\u00E9" };
            Assert.AreEqual("C3A9", changed.URI);
            Assert.ThrowsExactly<ArgumentNullException>(() => changed with { URIText = null });

            MintURIToken minted = new() { URIText = "\u00E9" };
            Assert.AreEqual("C3A9", minted.URI);
            Assert.AreEqual("\u00E9", minted.URIText);
            Assert.IsNull(new MintURIToken { URIText = null }.URI);
            Assert.Throws<ArgumentException>(() => new MintURIToken { URIText = "\uD800" });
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
