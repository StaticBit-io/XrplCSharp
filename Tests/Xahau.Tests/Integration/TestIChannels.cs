using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// Payment channels in XAH and in a token, with claims signed by this library. That the node pays a claim is what proves the
    /// bytes that the library signs.
    /// </summary>
    [TestClass]
    public class TestIChannels
    {
        private const uint Hour = 3600;

        [TestMethod]
        public async Task TestIChannel_OfXahPaysTheClaimsOfTheSender()
        {
            Party[] parties = await PartiesAsync(3);
            using Party owner = parties[0];
            using Party receiver = parties[1];
            using Party other = parties[2];
            using LedgerKey key = NewKey();
            await using XahauClient client = await RpcStand.ConnectAsync();
            XahauWallet signer = new(key, client.Network);

            string id = await OpenAsync(client, owner, receiver, Xah(5_000_000), key, destinationTag: 7);
            PayChannelEntry channel = (await ChannelAsync(client, id))!;
            Assert.AreEqual(owner.Address, channel.Account);
            Assert.AreEqual(receiver.Address, channel.Destination);
            Assert.AreEqual(Xah(5_000_000), channel.Amount);
            Assert.AreEqual(Xah(0), channel.Balance);
            Assert.AreEqual(Hour, channel.SettleDelay);
            Assert.AreEqual(7u, channel.DestinationTag);
            // The directory of the destination lists the channel too.
            Assert.IsNotNull(channel.DestinationNode);
            Assert.IsTrue(await DropsAsync(client, owner) < 45_000_000, "The amount left the balance.");

            ChannelClaim two = signer.SignClaim(channel, Xah(2_000_000));
            Assert.IsTrue(XahauWallet.VerifyClaim(channel, two));
            Assert.IsTrue(await NodeVerifiesAsync(client, channel, two));
            Assert.IsFalse(await NodeVerifiesAsync(client, channel, two with { Amount = Xah(2_000_001) }));

            await SendAsync(client, other, Take(other, channel, two), "tecNO_PERMISSION");
            long before = await DropsAsync(client, receiver);
            long fee = Fee(await SendAsync(client, receiver, Take(receiver, channel, two)));
            Assert.AreEqual(before + 2_000_000 - fee, await DropsAsync(client, receiver));
            Assert.AreEqual(Xah(2_000_000), (await ChannelAsync(client, id))!.Balance);
            // The claim names the total, so it pays once.
            await SendAsync(client, receiver, Take(receiver, channel, two), "tecUNFUNDED_PAYMENT");

            uint expiration = await LedgerClock.NowAsync() + (2 * Hour);
            PaymentChannelFund fund = new() { Account = owner.Address, Channel = id, Amount = Xah(1_000_000), Expiration = expiration };
            await SendAsync(client, receiver, fund with { Account = receiver.Address }, "tecNO_PERMISSION");
            await SendAsync(client, owner, fund with { Expiration = await LedgerClock.NowAsync() + 60 }, "temBAD_EXPIRATION");
            await SendAsync(client, owner, fund);
            channel = (await ChannelAsync(client, id))!;
            Assert.AreEqual(Xah(6_000_000), channel.Amount);
            Assert.AreEqual(expiration, channel.Expiration);

            // The sender of the channel pays without a claim.
            before = await DropsAsync(client, receiver);
            await SendAsync(client, owner, new PaymentChannelClaim { Account = owner.Address, Channel = id, Balance = Xah(3_000_000) });
            Assert.AreEqual(before + 1_000_000, await DropsAsync(client, receiver));

            // A claim for 6 XAH, of which the destination takes 4, and closes.
            ChannelClaim six = signer.SignClaim(channel, Xah(6_000_000));
            before = await DropsAsync(client, receiver);
            long ownerBefore = await DropsAsync(client, owner);
            fee = Fee(await SendAsync(client, receiver, Take(receiver, channel, six, Xah(4_000_000)) with
            {
                TypeFlags = PaymentChannelClaimFlags.tfClose,
            }));
            Assert.AreEqual(before + 1_000_000 - fee, await DropsAsync(client, receiver));
            Assert.AreEqual(ownerBefore + 2_000_000, await DropsAsync(client, owner), "What was not paid went back.");
            Assert.IsNull(await ChannelAsync(client, id));
        }

        [TestMethod]
        public async Task TestIChannel_ClaimsThatAreNotForItAreRefused()
        {
            Party[] parties = await PartiesAsync(2);
            using Party owner = parties[0];
            using Party closed = parties[1];
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party receiver = new(account);
            using LedgerKey key = NewKey();
            using LedgerKey otherKey = NewKey();
            await using XahauClient client = await RpcStand.ConnectAsync();
            XahauWallet signer = new(key, client.Network);

            await SendAsync(
                client, closed, new AccountSet { Account = closed.Address, SetFlag = AccountSetAsfFlag.asfDisallowIncomingPayChan });
            await SendAsync(client, owner, Create(owner, closed, Xah(1_000_000), key), "tecNO_PERMISSION");

            string first = await OpenAsync(client, owner, receiver, Xah(1_000_000), key);
            string second = await OpenAsync(client, owner, receiver, Xah(1_000_000), key);
            PayChannelEntry channel = (await ChannelAsync(client, first))!;
            PayChannelEntry another = (await ChannelAsync(client, second))!;
            ChannelClaim claim = signer.SignClaim(channel, Xah(1_000_000));

            Assert.IsFalse(XahauWallet.VerifyClaim(another, claim));
            Assert.ThrowsExactly<XahauTransactionException>(
                () => XahauWallet.Check(Take(receiver, another, claim) with { Channel = second }, client.Network));
            // Past the wallet: the node does not take the signature of one channel for another.
            Assert.AreEqual("temBAD_SIGNATURE", await RawAsync(account, new JsonObject
            {
                ["Channel"] = second,
                ["Balance"] = "1000000",
                ["Signature"] = claim.Signature,
                ["PublicKey"] = key.PublicKey,
            }));

            // Signed by a key that is not the one of the channel: it fits its own public key, so only the ledger can tell.
            ChannelClaim foreign = claim with { Signature = Sign(otherKey, XahauProtocol.Codec.EncodeForSigningClaim(first, 1_000_000)) };
            Assert.IsFalse(XahauWallet.VerifyClaim(channel, foreign));
            await SendAsync(
                client, receiver, Take(receiver, channel, foreign) with { PublicKey = otherKey.PublicKey }, "temBAD_SIGNER");

            // More than the channel holds.
            Assert.ThrowsExactly<ArgumentException>(() => signer.SignClaim(channel, Xah(2_000_000)));
            ChannelClaim tooMuch = new()
            {
                ChannelId = first,
                Amount = Xah(2_000_000),
                Signature = Sign(key, XahauProtocol.Codec.EncodeForSigningClaim(first, 2_000_000)),
            };
            Assert.IsFalse(XahauWallet.VerifyClaim(channel, tooMuch));
            await SendAsync(client, receiver, Take(receiver, channel, tooMuch), "tecUNFUNDED_PAYMENT");

            // A balance above the amount is malformed and costs nothing; before fix1512 it was a claim that cost its fee.
            Assert.AreEqual(
                "temBAD_AMOUNT",
                await RawAsync(account, new JsonObject { ["Channel"] = first, ["Balance"] = "2", ["Amount"] = "1" }));

            // An amount without a balance: the node takes the transaction and the fee and pays nothing. The wallet refuses it.
            Assert.AreEqual("tesSUCCESS", await RawAsync(account, new JsonObject { ["Channel"] = first, ["Amount"] = "1000000" }));
            Assert.AreEqual(Xah(0), (await ChannelAsync(client, first))!.Balance);
        }

        [TestMethod]
        public async Task TestIChannel_ThatEndedPaysNothing()
        {
            Party[] parties = await PartiesAsync(3);
            using Party owner = parties[0];
            using Party receiver = parties[1];
            using Party other = parties[2];
            // The claims of this test are signed with a key of the other kind.
            using LedgerKey key = LedgerKey.FromEntropy(RandomNumberGenerator.GetBytes(16), "secp256k1");
            await using XahauClient client = await RpcStand.ConnectAsync();
            XahauWallet signer = new(key, client.Network);
            const uint delay = 45;

            // An end that has passed is taken, and anybody's transaction then closes the channel.
            string dead = await OpenAsync(
                client, owner, receiver, Xah(1_000_000), key, cancelAfter: await LedgerClock.NowAsync() - 100);
            long ownerBefore = await DropsAsync(client, owner);
            await SendAsync(client, other, new PaymentChannelClaim { Account = other.Address, Channel = dead });
            Assert.IsNull(await ChannelAsync(client, dead));
            Assert.AreEqual(ownerBefore + 1_000_000, await DropsAsync(client, owner));

            // When all of it was paid out, the sender closes at once.
            string paid = await OpenAsync(client, owner, receiver, Xah(1_000_000), key);
            await SendAsync(client, owner, new PaymentChannelClaim { Account = owner.Address, Channel = paid, Balance = Xah(1_000_000) });
            Assert.IsNotNull(await ChannelAsync(client, paid));
            await SendAsync(client, owner, new PaymentChannelClaim
            {
                Account = owner.Address,
                Channel = paid,
                TypeFlags = PaymentChannelClaimFlags.tfClose,
            });
            Assert.IsNull(await ChannelAsync(client, paid));

            string id = await OpenAsync(client, owner, receiver, Xah(5_000_000), key, settleDelay: delay);
            PayChannelEntry channel = (await ChannelAsync(client, id))!;
            ChannelClaim one = signer.SignClaim(channel, Xah(1_000_000));
            ChannelClaim two = signer.SignClaim(channel, Xah(2_000_000));
            Assert.IsTrue(await NodeVerifiesAsync(client, channel, one));
            PaymentChannelClaim close = new() { Account = owner.Address, Channel = id, TypeFlags = PaymentChannelClaimFlags.tfClose };
            PaymentChannelClaim renew = close with { TypeFlags = PaymentChannelClaimFlags.tfRenew };

            await SendAsync(client, owner, close);
            Assert.IsNotNull((await ChannelAsync(client, id))!.Expiration, "The sender has to wait.");
            await SendAsync(client, receiver, renew with { Account = receiver.Address }, "tecNO_PERMISSION");
            await SendAsync(client, owner, renew);
            Assert.IsNull((await ChannelAsync(client, id))!.Expiration);

            await SendAsync(client, owner, close);
            uint expiration = (await ChannelAsync(client, id))!.Expiration!.Value;
            long before = await DropsAsync(client, receiver);
            long fee = Fee(await SendAsync(client, receiver, Take(receiver, channel, one)));
            Assert.AreEqual(before + 1_000_000 - fee, await DropsAsync(client, receiver), "In time.");

            await LedgerClock.WaitPastAsync(expiration);
            before = await DropsAsync(client, receiver);
            ownerBefore = await DropsAsync(client, owner);
            // It succeeds, closes the channel and pays nothing to the destination.
            fee = Fee(await SendAsync(client, receiver, Take(receiver, channel, two)));
            Assert.AreEqual(before - fee, await DropsAsync(client, receiver));
            Assert.AreEqual(ownerBefore + 4_000_000, await DropsAsync(client, owner));
            Assert.IsNull(await ChannelAsync(client, id));
        }

        [TestMethod]
        public async Task TestIChannel_OfATokenPaysClaimsOutOfTheLockedBalance()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party owner = parties[1];
            using Party receiver = parties[2];
            using Party otherIssuer = parties[3];
            using LedgerKey key = NewKey();
            await using XahauClient client = await RpcStand.ConnectAsync();
            XahauWallet signer = new(key, client.Network);
            // Before the lines are made: they take the setting of the issuer then.
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDefaultRipple,
                TransferRate = 1_250_000_000,
            });
            await SendAsync(client, owner, new TrustSet { Account = owner.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = owner.Address, Amount = Usd(issuer, "20") });

            string id = await OpenAsync(client, owner, receiver, Usd(issuer, "12.5"), key);
            PayChannelEntry channel = (await ChannelAsync(client, id))!;
            Assert.AreEqual(Usd(issuer, "12.5"), channel.Amount);
            Assert.AreEqual(1_250_000_000u, channel.TransferRate);
            Assert.AreEqual(12.5m, await LockedAsync(client, owner, issuer));

            // A whole value. The sender cannot make the line of the destination; the destination can.
            ChannelClaim five = signer.SignClaim(channel, Usd(issuer, "5"));
            Assert.IsTrue(XahauWallet.VerifyClaim(channel, five));
            Assert.IsTrue(await NodeVerifiesAsync(client, channel, five));
            await SendAsync(
                client, owner, new PaymentChannelClaim { Account = owner.Address, Channel = id, Balance = five.Amount }, "tecNO_LINE");
            await SendAsync(client, receiver, Take(receiver, channel, five));
            // The fee of the issuer comes out of the claim: 5 at the rate 1.25.
            Assert.AreEqual(4m, await HeldAsync(client, receiver, issuer));
            Assert.AreEqual(15m, await HeldAsync(client, owner, issuer));
            Assert.AreEqual(7.5m, await LockedAsync(client, owner, issuer));

            // A fraction, as the total.
            ChannelClaim more = signer.SignClaim(channel, Usd(issuer, "7.5"));
            Assert.IsTrue(await NodeVerifiesAsync(client, channel, more));
            await SendAsync(client, receiver, Take(receiver, channel, more));
            Assert.AreEqual(6m, await HeldAsync(client, receiver, issuer));
            Assert.AreEqual(12.5m, await HeldAsync(client, owner, issuer));
            Assert.AreEqual(5m, await LockedAsync(client, owner, issuer));

            // The same currency of another issuer.
            XahauAmount foreign = Usd(otherIssuer, "10");
            Assert.ThrowsExactly<ArgumentException>(() => signer.SignClaim(channel, foreign));
            ChannelClaim wrong = new()
            {
                ChannelId = id,
                Amount = foreign,
                Signature = Sign(key, XahauProtocol.Codec.EncodeForSigningClaim(id, "10", "USD", otherIssuer.Address)),
            };
            Assert.IsFalse(XahauWallet.VerifyClaim(channel, wrong));
            await SendAsync(client, receiver, Take(receiver, channel, wrong), "temBAD_CURRENCY");

            await SendAsync(client, owner, new PaymentChannelFund { Account = owner.Address, Channel = id, Amount = Usd(issuer, "2.5") });
            Assert.AreEqual(Usd(issuer, "15"), (await ChannelAsync(client, id))!.Amount);
            Assert.AreEqual(7.5m, await LockedAsync(client, owner, issuer));

            await SendAsync(client, receiver, new PaymentChannelClaim
            {
                Account = receiver.Address,
                Channel = id,
                TypeFlags = PaymentChannelClaimFlags.tfClose,
            });
            Assert.IsNull(await ChannelAsync(client, id));
            Assert.IsNull((await LineAsync(client, owner, issuer))!.LockedBalance, "The rest is free again.");
            Assert.AreEqual(12.5m, await HeldAsync(client, owner, issuer));
        }

        /// <summary>Why the wallet refuses a channel in the sender's own token. The channel is made past it.</summary>
        [TestMethod]
        public async Task TestIChannel_OfTheIssuersOwnTokenPaysAndCannotBeClosed()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party issuer = new(account);
            Party[] parties = await PartiesAsync(1);
            using Party receiver = parties[0];
            using LedgerKey key = NewKey();
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(
                client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            await SendAsync(client, receiver, new TrustSet { Account = receiver.Address, LimitAmount = Usd(issuer, "100") });
            JsonNode created = await XahauStand.SubmitAsync(
                new JsonObject
                {
                    ["TransactionType"] = "PaymentChannelCreate",
                    ["Account"] = issuer.Address,
                    ["Destination"] = receiver.Address,
                    ["Amount"] = new JsonObject { ["currency"] = "USD", ["issuer"] = issuer.Address, ["value"] = "10" },
                    ["SettleDelay"] = Hour,
                    ["PublicKey"] = key.PublicKey,
                },
                account.Secret);
            Assert.AreEqual("tesSUCCESS", created["engine_result"]!.GetValue<string>(), created.ToJsonString());

            string id = LedgerIds.PayChannel(issuer.Address, receiver.Address, RpcStand.SequenceOf(created));
            PayChannelEntry channel = (await ChannelAsync(client, id))!;
            ChannelClaim claim = new XahauWallet(key, client.Network).SignClaim(channel, Usd(issuer, "3"));
            await SendAsync(client, receiver, Take(receiver, channel, claim));
            Assert.AreEqual(3m, await HeldAsync(client, receiver, issuer));

            await SendAsync(client, receiver, new PaymentChannelClaim
            {
                Account = receiver.Address,
                Channel = id,
                TypeFlags = PaymentChannelClaimFlags.tfClose,
            }, "tecNO_LINE");
            Assert.IsNotNull(await ChannelAsync(client, id));
        }

        private static XahauAmount Xah(long drops) => XahauAmount.Native(drops);

        private static LedgerKey NewKey() => LedgerKey.FromEntropy(RandomNumberGenerator.GetBytes(16), "ed25519");

        private static string Sign(LedgerKey key, string bytes) => Convert.ToHexString(key.Sign(Convert.FromHexString(bytes)));

        private static PaymentChannelCreate Create(Party owner, Party receiver, XahauAmount amount, LedgerKey key) => new()
        {
            Account = owner.Address,
            Destination = receiver.Address,
            Amount = amount,
            SettleDelay = Hour,
            PublicKey = key.PublicKey,
        };

        /// <summary>Opens a channel and gives its id, which is checked against what the node made.</summary>
        private static async Task<string> OpenAsync(
            IXahauClient client,
            Party owner,
            Party receiver,
            XahauAmount amount,
            LedgerKey key,
            uint settleDelay = Hour,
            uint? cancelAfter = null,
            uint? destinationTag = null)
        {
            XahauTransactionResponse created = (await SendAsync(client, owner, Create(owner, receiver, amount, key) with
            {
                SettleDelay = settleDelay,
                CancelAfter = cancelAfter,
                DestinationTag = destinationTag,
            }))!;
            string id = LedgerIds.PayChannel(owner.Address, receiver.Address, created.Sequence!.Value);
            Assert.AreEqual(id, TestIEscrow.CreatedId(created, "PayChannel"));
            return id;
        }

        /// <summary>The transaction with which a destination takes what a claim allows.</summary>
        private static PaymentChannelClaim Take(
            Party sender, PayChannelEntry channel, ChannelClaim claim, XahauAmount? balance = null) => new()
        {
            Account = sender.Address,
            Channel = claim.ChannelId,
            Amount = claim.Amount,
            Balance = balance ?? claim.Amount,
            Signature = claim.Signature,
            PublicKey = channel.PublicKey,
        };

        private static Task<PayChannelEntry?> ChannelAsync(IXahauClient client, string id)
            => EntryAsync<PayChannelEntry>(client, XahauLedgerEntrySelector.Index(id));

        private static async Task<bool> NodeVerifiesAsync(IXahauClient client, PayChannelEntry channel, ChannelClaim claim)
        {
            ChannelVerifyRequest request = new()
            {
                PublicKey = channel.PublicKey,
                ChannelId = claim.ChannelId,
                Amount = claim.Amount,
                Signature = claim.Signature,
            };
            return (await RpcStand.CallAsync<ChannelVerifyResponse>(client, request)).Result.SignatureVerified!.Value;
        }

        /// <summary>A claim that the node signs itself, so that the wallet does not see it.</summary>
        private static async Task<string> RawAsync(TestAccount sender, JsonObject fields)
        {
            fields["TransactionType"] = "PaymentChannelClaim";
            fields["Account"] = sender.Address;
            return (await XahauStand.SubmitAsync(fields, sender.Secret))["engine_result"]!.GetValue<string>();
        }

        private static long Fee(XahauTransactionResponse? sent)
        {
            Assert.IsTrue(sent!.Fee!.TryGetDrops(out long fee));
            return fee;
        }

        private static async Task<decimal> LockedAsync(IXahauClient client, Party holder, Party issuer)
        {
            Assert.IsTrue((await LineAsync(client, holder, issuer))!.LockedBalance!.TryGetDecimal(out decimal locked));
            // Like the balance, it is negative when the holder is the high side.
            return Math.Abs(locked);
        }
    }
}
