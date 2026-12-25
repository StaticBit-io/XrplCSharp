using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary><c>Remit</c> made with the class of the library: what arrives, and what the sender pays for it.</summary>
    [TestClass]
    public class TestIRemit
    {
        private const string Hash = WalletTransactions.Hash;

        private const long AccountReserve = 1_000_000;
        private const long ObjectReserve = 200_000;

        /// <summary>
        /// Several amounts, a token that the sender has and a minted one, to an account that does not exist, and the sender pays
        /// for all of it.
        /// </summary>
        [TestMethod]
        public async Task TestIRemit_CreatesTheReceiverAndTheSenderPaysEveryReserve()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party sender = parties[1];
            using Party informed = parties[2];
            using LedgerKey newKey = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519");
            string receiver = newKey.DerivedAddress;
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDefaultRipple,
                TransferRate = 1_005_000_000,
            });
            await SendAsync(client, sender, new TrustSet { Account = sender.Address, LimitAmount = Usd(issuer, "1000") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = sender.Address,
                Amount = Usd(issuer, "100"),
            });
            URITokenMint mine = new() { Account = sender.Address, URI = URITokenMint.UriFromText($"remit:{receiver}:mine") };
            string handed = LedgerIds.UriToken(sender.Address, Convert.FromHexString(mine.URI));
            await SendAsync(client, sender, mine);
            await SendAsync(client, sender, new URITokenCreateSellOffer
            {
                Account = sender.Address,
                URITokenId = handed,
                Amount = XahauAmount.Native(7),
                Destination = informed.Address,
            });
            long before = await DropsAsync(client, sender);
            uint owned = (await AccountAsync(client, sender)).OwnerCount!.Value;
            MintURIToken mint = new()
            {
                URIText = $"remit:{receiver}:new",
                Digest = Hash,
                EntryFlags = URITokenMintFlags.tfBurnable,
            };

            RemitResponse sent = (RemitResponse)(await SendAsync(client, sender, new Remit
            {
                Account = sender.Address,
                Destination = receiver,
                Amounts =
                [
                    new AmountEntry { Amount = XahauAmount.Native(2_000_000) },
                    new AmountEntry { Amount = Usd(issuer, "10") },
                ],
                URITokenIds = [handed],
                MintURIToken = mint,
                DestinationTag = 7,
                InvoiceId = Hash,
                Blob = "AABB",
                Inform = informed.Address,
            }))!;

            Assert.AreEqual(informed.Address, sent.Inform);
            Assert.AreEqual(2, sent.Amounts!.Count);
            Assert.IsTrue(sent.Fee!.TryGetDrops(out long fee));
            long reserves = AccountReserve + (3 * ObjectReserve);
            AccountRootEntry made = await RootAsync(client, receiver);
            Assert.IsTrue(made.Balance!.TryGetDrops(out long received));
            Assert.AreEqual(2_000_000 + reserves, received, "The reserves are in the balance of the receiver.");
            Assert.AreEqual(3u, made.OwnerCount, "A trust line and two tokens.");
            Assert.AreEqual(before - fee - 2_000_000 - reserves, await DropsAsync(client, sender));
            Assert.AreEqual(owned - 1, (await AccountAsync(client, sender)).OwnerCount, "The token left the sender.");
            // 10 arrive whole, and the sender pays the transfer fee on top.
            Assert.AreEqual(89.95m, await HeldAsync(client, sender, issuer));
            RippleStateEntry line = (await EntryAsync<RippleStateEntry>(
                client, XahauLedgerEntrySelector.RippleState(receiver, issuer.Address, "USD")))!;
            Assert.IsTrue(line.Balance!.TryGetDecimal(out decimal balance));
            Assert.AreEqual(10m, Math.Abs(balance));
            Assert.IsTrue(line.LowLimit!.TryGetDecimal(out decimal low));
            Assert.IsTrue(line.HighLimit!.TryGetDecimal(out decimal high));
            Assert.AreEqual(0m, low + high, "Nobody trusted the issuer.");

            URITokenEntry moved = (await TokenAsync(client, handed))!;
            Assert.AreEqual(receiver, moved.Owner);
            Assert.AreEqual(sender.Address, moved.Issuer);
            Assert.IsNull(moved.Amount, "The offer is gone.");
            Assert.IsNull(moved.Destination);
            URITokenEntry minted = (await TokenAsync(
                client, LedgerIds.UriToken(sender.Address, Convert.FromHexString(mint.URI!))))!;
            Assert.AreEqual(receiver, minted.Owner);
            Assert.AreEqual(sender.Address, minted.Issuer);
            Assert.AreEqual(Hash, minted.Digest);
            Assert.AreEqual(URITokenFlags.Burnable, minted.EntryFlags);
        }

        /// <summary>An account to itself has no trust line, so the node charges for one that it does not make.</summary>
        [TestMethod]
        public async Task TestIRemit_OfATokenToItsIssuerCostsTheReserveOfALineToo()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = holder.Address,
                Amount = Usd(issuer, "10"),
            });
            long issuerBefore = await DropsAsync(client, issuer);
            uint owned = (await AccountAsync(client, issuer)).OwnerCount!.Value;

            await SendAsync(client, holder, new Remit
            {
                Account = holder.Address,
                Destination = issuer.Address,
                Amounts = [new AmountEntry { Amount = Usd(issuer, "4") }],
            });

            Assert.AreEqual(issuerBefore + ObjectReserve, await DropsAsync(client, issuer));
            Assert.AreEqual(owned, (await AccountAsync(client, issuer)).OwnerCount);
            Assert.AreEqual(6m, await HeldAsync(client, holder, issuer));
        }

        /// <summary>
        /// The receiver can keep it away, but not by forbidding trust lines, and nothing arrives when one part fails.
        /// </summary>
        [TestMethod]
        public async Task TestIRemit_IsRefusedAsAWholeAndByTheReceiversSettings()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party sender = parties[1];
            using Party receiver = parties[2];
            using Party closed = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SetAsync(client, issuer, AccountSetAsfFlag.asfDefaultRipple);
            foreach (Party token in new[] { issuer, closed })
            {
                await SendAsync(client, sender, new TrustSet { Account = sender.Address, LimitAmount = Usd(token, "100") });
                await SendAsync(client, token, new Payment
                {
                    Account = token.Address,
                    Destination = sender.Address,
                    Amount = Usd(token, "10"),
                });
            }
            Remit remit = new()
            {
                Account = sender.Address,
                Destination = receiver.Address,
                Amounts = [new AmountEntry { Amount = Usd(issuer, "1") }],
            };

            // The other issuer does not let his token ripple from one holder to another.
            await SendAsync(
                client,
                sender,
                remit with { Amounts = [new AmountEntry { Amount = Usd(closed, "1") }] },
                "tecPATH_DRY");

            // XAH that the sender does not have, after a token that he has.
            await SendAsync(
                client,
                sender,
                remit with { Amounts = [.. remit.Amounts!, new AmountEntry { Amount = XahauAmount.Native(60_000_000) }] },
                "tecUNFUNDED_PAYMENT");
            Assert.AreEqual(10m, await HeldAsync(client, sender, issuer));
            Assert.IsNull(await LineAsync(client, receiver, issuer));

            await SetAsync(client, receiver, AccountSetAsfFlag.asfRequireDest);
            await SendAsync(client, sender, remit, "tecDST_TAG_NEEDED");
            await SetAsync(client, receiver, AccountSetAsfFlag.asfDisallowIncomingRemit);
            await SendAsync(client, sender, remit with { DestinationTag = 1 }, "tecNO_PERMISSION");
            await SendAsync(client, receiver, new AccountSet
            {
                Account = receiver.Address,
                ClearFlag = AccountSetAsfFlag.asfDisallowIncomingRemit,
            });

            await SetAsync(client, receiver, AccountSetAsfFlag.asfDisallowIncomingTrustline);
            await SendAsync(client, sender, remit with { DestinationTag = 1 });
            Assert.AreEqual(1m, await HeldAsync(client, receiver, issuer), "A new line in spite of the setting.");

            // Neither does the limit of a line that is there.
            await SendAsync(client, receiver, new TrustSet { Account = receiver.Address, LimitAmount = Usd(issuer, "2") });
            await SendAsync(
                client, sender, remit with { DestinationTag = 1, Amounts = [new AmountEntry { Amount = Usd(issuer, "5") }] });
            RippleStateEntry small = (await LineAsync(client, receiver, issuer))!;
            XahauAmount limit = small.LowLimit!.Issuer == receiver.Address ? small.LowLimit : small.HighLimit!;
            Assert.IsTrue(limit.TryGetDecimal(out decimal most));
            Assert.AreEqual(2m, most);
            Assert.AreEqual(6m, await HeldAsync(client, receiver, issuer));

            await SendAsync(client, sender, new Remit
            {
                Account = sender.Address,
                Destination = receiver.Address,
                DestinationTag = 1,
                URITokenIds = [Hash],
            }, "tecNO_ENTRY");
            MintURIToken mint = new() { URIText = $"remit:{sender.Address}" };
            Remit minting = new()
            {
                Account = sender.Address,
                Destination = receiver.Address,
                DestinationTag = 1,
                MintURIToken = mint,
            };
            await SendAsync(client, sender, minting);
            await SendAsync(client, sender, minting, "tecDUPLICATE");
        }

        /// <summary>
        /// Why the wallet refuses <c>tfFullyCanonicalSig</c> in a minted token: the node writes it there, and then the issuer
        /// cannot burn the token that says it is burnable.
        /// </summary>
        [TestMethod]
        public async Task TestIRemit_PastTheWalletAFlagKeepsTheIssuerFromBurning()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party issuer = new(accounts[0]);
            using Party receiver = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            string uri = URITokenMint.UriFromText($"flag:{issuer.Address}");

            JsonNode result = await XahauStand.SubmitAsync(
                new JsonObject
                {
                    ["TransactionType"] = "Remit",
                    ["Account"] = issuer.Address,
                    ["Destination"] = receiver.Address,
                    ["MintURIToken"] = new JsonObject { ["URI"] = uri, ["Flags"] = 0x80000001u },
                },
                accounts[0].Secret);
            Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>(), result.ToJsonString());

            string id = LedgerIds.UriToken(issuer.Address, Convert.FromHexString(uri));
            Assert.AreEqual(0x80000001u, (await TokenAsync(client, id))!.Flags);
            await SendAsync(client, issuer, new URITokenBurn { Account = issuer.Address, URITokenId = id }, "tecNO_PERMISSION");
        }

        private static Task SetAsync(IXahauClient client, Party party, AccountSetAsfFlag flag)
            => SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = flag });

        private static async Task<AccountRootEntry> RootAsync(IXahauClient client, string address)
            => (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(address)))!;

        private static Task<URITokenEntry?> TokenAsync(IXahauClient client, string id)
            => EntryAsync<URITokenEntry>(client, XahauLedgerEntrySelector.UriTokenById(id));
    }
}
