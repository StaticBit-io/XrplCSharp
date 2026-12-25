using System;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>URI tokens, made and traded with the classes of the library.</summary>
    [TestClass]
    public class TestIUriToken
    {
        private const string Hash = WalletTransactions.Hash;

        [TestMethod]
        public async Task TestIURITokenMint_MakesATokenWithTheIdKnownBefore()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party other = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            URITokenMint mint = new()
            {
                Account = issuer.Address,
                URI = URITokenMint.UriFromText($"mint:{issuer.Address}"),
                Digest = Hash,
                TypeFlags = URITokenMintFlags.tfBurnable,
            };
            string id = LedgerIds.UriToken(issuer.Address, Convert.FromHexString(mint.URI));

            await SendAsync(client, issuer, mint);

            URITokenEntry token = (await TokenAsync(client, id))!;
            Assert.AreEqual(issuer.Address, token.Owner);
            Assert.AreEqual(issuer.Address, token.Issuer);
            Assert.AreEqual(mint.URI, token.URI);
            Assert.AreEqual(Hash, token.Digest);
            Assert.AreEqual(URITokenFlags.Burnable, token.EntryFlags);
            Assert.IsNull(token.Amount);
            Assert.AreEqual(1u, (await AccountAsync(client, issuer)).OwnerCount);
            await SendAsync(client, issuer, mint with { Digest = null }, "tecDUPLICATE");

            // The same URI of another account is another token.
            await SendAsync(client, other, mint with { Account = other.Address });
            string second = LedgerIds.UriToken(other.Address, Convert.FromHexString(mint.URI));
            Assert.AreNotEqual(id, second);
            Assert.AreEqual(other.Address, (await TokenAsync(client, second))!.Issuer);
        }

        [TestMethod]
        public async Task TestIURITokenBuy_PaysAllOfTheAmountAndNotThePrice()
        {
            Party[] parties = await PartiesAsync(2);
            using Party seller = parties[0];
            using Party buyer = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            string id = await MintAsync(client, seller, "over");
            await SendAsync(client, seller, Offer(seller, id, XahauAmount.Native(1_000_000), null));
            Assert.AreEqual(XahauAmount.Native(1_000_000), (await TokenAsync(client, id))!.Amount);
            URITokenBuy buy = new() { Account = buyer.Address, URITokenId = id, Amount = XahauAmount.Native(999_999) };

            await SendAsync(client, buyer, buy, "tecINSUFFICIENT_PAYMENT");
            long sellerBefore = await DropsAsync(client, seller);
            long buyerBefore = await DropsAsync(client, buyer);

            XahauTransactionResponse bought =
                (await SendAsync(client, buyer, buy with { Amount = XahauAmount.Native(3_000_000) }))!;

            Assert.IsTrue(bought.Fee!.TryGetDrops(out long fee));
            Assert.AreEqual(sellerBefore + 3_000_000, await DropsAsync(client, seller));
            Assert.AreEqual(buyerBefore - 3_000_000 - fee, await DropsAsync(client, buyer));
            URITokenEntry token = (await TokenAsync(client, id))!;
            Assert.AreEqual(buyer.Address, token.Owner);
            Assert.AreEqual(seller.Address, token.Issuer);
            Assert.IsNull(token.Amount);
            Assert.AreEqual(0u, (await AccountAsync(client, seller)).OwnerCount);
            Assert.AreEqual(1u, (await AccountAsync(client, buyer)).OwnerCount);
            await SendAsync(client, seller, buy with { Account = seller.Address }, "tecNO_PERMISSION");
        }

        /// <summary>The seller needs no trust line, and gets the price less the transfer fee.</summary>
        [TestMethod]
        public async Task TestIURITokenBuy_InATokenTakesTheTransferFeeFromTheSeller()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party seller = parties[1];
            using Party buyer = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDefaultRipple,
                TransferRate = 1_250_000_000,
            });
            await SendAsync(client, buyer, new TrustSet { Account = buyer.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = buyer.Address,
                Amount = Usd(issuer, "20"),
            });
            string id = await MintAsync(client, seller, "iou");
            await SendAsync(client, seller, Offer(seller, id, Usd(issuer, "10"), null));

            await SendAsync(client, buyer, new URITokenBuy
            {
                Account = buyer.Address,
                URITokenId = id,
                Amount = Usd(issuer, "10"),
            });

            Assert.AreEqual(10m, await HeldAsync(client, buyer, issuer));
            Assert.AreEqual(8m, await HeldAsync(client, seller, issuer));
            Assert.AreEqual(buyer.Address, (await TokenAsync(client, id))!.Owner);
            Assert.AreEqual(1u, (await AccountAsync(client, seller)).OwnerCount, "The line that the sale made.");
        }

        [TestMethod]
        public async Task TestIURITokenCreateSellOffer_ForOneBuyerIsOpenedToAllByAnOfferWithoutHim()
        {
            Party[] parties = await PartiesAsync(3);
            using Party seller = parties[0];
            using Party chosen = parties[1];
            using Party stranger = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            string id = await MintAsync(client, seller, "private");
            await SendAsync(client, seller, Offer(seller, id, XahauAmount.Native(1_000_000), chosen.Address));
            Assert.AreEqual(chosen.Address, (await TokenAsync(client, id))!.Destination);
            URITokenBuy buy = new() { Account = stranger.Address, URITokenId = id, Amount = XahauAmount.Native(2_000_000) };

            await SendAsync(client, stranger, buy, "tecNO_PERMISSION");
            await SendAsync(client, stranger, Offer(stranger, id, XahauAmount.Native(1), null), "tecNO_PERMISSION");

            // A new price, and the buyer is left out.
            await SendAsync(client, seller, Offer(seller, id, XahauAmount.Native(2_000_000), null));
            URITokenEntry open = (await TokenAsync(client, id))!;
            Assert.IsNull(open.Destination);
            Assert.AreEqual(XahauAmount.Native(2_000_000), open.Amount);
            await SendAsync(client, stranger, buy);
            Assert.AreEqual(stranger.Address, (await TokenAsync(client, id))!.Owner);
        }

        /// <summary>A token offered for nothing from the start is a gift that its receiver has to take.</summary>
        [TestMethod]
        public async Task TestIURITokenMint_OffersTheTokenToOneAccountAtOnce()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            URITokenMint mint = new()
            {
                Account = issuer.Address,
                URI = URITokenMint.UriFromText($"gift:{issuer.Address}"),
                Amount = XahauAmount.Native(0),
                Destination = receiver.Address,
            };
            string id = LedgerIds.UriToken(issuer.Address, Convert.FromHexString(mint.URI));

            await SendAsync(client, issuer, mint);
            URITokenEntry offered = (await TokenAsync(client, id))!;
            Assert.AreEqual(issuer.Address, offered.Owner);
            Assert.AreEqual(receiver.Address, offered.Destination);
            Assert.AreEqual(XahauAmount.Native(0), offered.Amount);

            await SendAsync(client, receiver, new URITokenBuy
            {
                Account = receiver.Address,
                URITokenId = id,
                Amount = XahauAmount.Native(0),
            });
            Assert.AreEqual(receiver.Address, (await TokenAsync(client, id))!.Owner);
        }

        [TestMethod]
        public async Task TestIURITokenCancelSellOffer_TakesTheOfferBack()
        {
            Party[] parties = await PartiesAsync(2);
            using Party seller = parties[0];
            using Party buyer = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            string id = await MintAsync(client, seller, "cancel");
            await SendAsync(client, seller, Offer(seller, id, XahauAmount.Native(1_000_000), buyer.Address));
            URITokenCancelSellOffer cancel = new() { Account = seller.Address, URITokenId = id };

            await SendAsync(client, buyer, cancel with { Account = buyer.Address }, "tecNO_PERMISSION");
            await SendAsync(client, seller, cancel);
            URITokenEntry token = (await TokenAsync(client, id))!;
            Assert.IsNull(token.Amount);
            Assert.IsNull(token.Destination);
            // There is nothing to cancel, and the node takes the fee and says success.
            await SendAsync(client, seller, cancel with { SourceTag = 1 });
            await SendAsync(
                client,
                buyer,
                new URITokenBuy { Account = buyer.Address, URITokenId = id, Amount = XahauAmount.Native(1_000_000) },
                "tecNO_PERMISSION");
        }

        [TestMethod]
        public async Task TestIURITokenBurn_IsForTheOwnerAndForTheIssuerOfABurnableToken()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party owner = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            string burnable = await GiveAsync(client, issuer, owner, "burnable", URITokenMintFlags.tfBurnable);
            string kept = await GiveAsync(client, issuer, owner, "kept", URITokenMintFlags.None);
            Assert.AreEqual(2u, (await AccountAsync(client, owner)).OwnerCount);
            URITokenBurn burn = new() { Account = issuer.Address, URITokenId = kept };

            await SendAsync(client, issuer, burn, "tecNO_PERMISSION");
            await SendAsync(client, issuer, burn with { URITokenId = burnable });
            Assert.IsNull(await TokenAsync(client, burnable));
            await SendAsync(client, owner, burn with { Account = owner.Address });
            Assert.IsNull(await TokenAsync(client, kept));

            Assert.AreEqual(0u, (await AccountAsync(client, owner)).OwnerCount);
            await SendAsync(client, owner, burn with { Account = owner.Address, SourceTag = 1 }, "tecNO_ENTRY");
        }

        private static async Task<string> MintAsync(
            IXahauClient client, Party issuer, string name, URITokenMintFlags flags = URITokenMintFlags.None)
        {
            URITokenMint mint = new()
            {
                Account = issuer.Address,
                URI = URITokenMint.UriFromText($"{name}:{issuer.Address}"),
                TypeFlags = flags,
            };
            await SendAsync(client, issuer, mint);
            return LedgerIds.UriToken(issuer.Address, Convert.FromHexString(mint.URI));
        }

        /// <summary>A token of one account that another one owns.</summary>
        private static async Task<string> GiveAsync(
            IXahauClient client, Party issuer, Party owner, string name, URITokenMintFlags flags)
        {
            string id = await MintAsync(client, issuer, name, flags);
            await SendAsync(client, issuer, new Remit
            {
                Account = issuer.Address,
                Destination = owner.Address,
                URITokenIds = [id],
            });
            return id;
        }

        private static URITokenCreateSellOffer Offer(Party sender, string id, XahauAmount price, string? buyer)
            => new() { Account = sender.Address, URITokenId = id, Amount = price, Destination = buyer };

        private static Task<URITokenEntry?> TokenAsync(IXahauClient client, string id)
            => EntryAsync<URITokenEntry>(client, XahauLedgerEntrySelector.UriTokenById(id));
    }
}
