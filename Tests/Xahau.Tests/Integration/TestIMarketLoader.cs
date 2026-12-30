using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.AddressCodec;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>What the loader of a market reads from a node, held against what the node gives in its bytes.</summary>
    [TestClass]
    public class TestIMarketLoader
    {
        [TestMethod]
        public async Task TestIMarket_HasItsLinesAsTheLedgerWritesThem()
        {
            Party[] parties = await PartiesAsync(3);
            using Party one = parties[0];
            using Party two = parties[1];
            using Party three = parties[2];
            // The issuer between the two holders by its id: it is the high account of one line and the low one of the other.
            Party[] ordered = parties
                .OrderBy(party => Convert.ToHexString(XrplCodec.DecodeAccountID(party.Address)), StringComparer.Ordinal)
                .ToArray();
            (Party low, Party issuer, Party high) = (ordered[0], ordered[1], ordered[2]);
            await using XahauClient client = await RpcStand.ConnectAsync();

            // Both sides ask for authorization, which each of them gives to the other. Before the lines are made.
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfRequireAuth });
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            foreach ((Party holder, uint quality) in new[] { (low, 990_000_000u), (high, 980_000_000u) })
            {
                await SendAsync(client, holder, new AccountSet { Account = holder.Address, SetFlag = AccountSetAsfFlag.asfRequireAuth });
                await SendAsync(
                    client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });
                await SendAsync(client, issuer, new TrustSet
                {
                    Account = issuer.Address,
                    LimitAmount = Usd(holder, "0"),
                    TypeFlags = TrustSetFlags.tfSetfAuth,
                });
                await SendAsync(client, holder, new TrustSet
                {
                    Account = holder.Address,
                    LimitAmount = Usd(issuer, "100"),
                    TypeFlags = TrustSetFlags.tfSetfAuth,
                });
                await SendAsync(
                    client, issuer, new Payment { Account = issuer.Address, Destination = holder.Address, Amount = Usd(issuer, "20") });
                // After the payment, which the qualities would change.
                await SendAsync(client, holder, new TrustSet
                {
                    Account = holder.Address,
                    LimitAmount = Usd(issuer, "100"),
                    QualityIn = quality,
                    QualityOut = quality + 30_000_000,
                });
            }

            // A different amount is locked on each line.
            uint finishAfter = await LedgerClock.NowAsync() + 3600;
            foreach ((Party holder, Party other, string locked) in new[] { (low, high, "7"), (high, low, "3") })
            {
                await SendAsync(client, holder, new EscrowCreate
                {
                    Account = holder.Address,
                    Destination = other.Address,
                    Amount = Usd(issuer, locked),
                    FinishAfter = finishAfter,
                });
            }

            foreach (Party holder in new[] { low, high })
            {
                await SendAsync(client, issuer, new TrustSet
                {
                    Account = issuer.Address,
                    LimitAmount = Usd(holder, "0"),
                    TypeFlags = TrustSetFlags.tfSetFreeze,
                });
                await SendAsync(client, holder, new TrustSet
                {
                    Account = holder.Address,
                    LimitAmount = Usd(issuer, "100"),
                    TypeFlags = TrustSetFlags.tfSetFreeze,
                });
            }

            // Each holder sells what is on its line, which the engine then reads.
            XahauMarket market = await XahauMarket.LoadAsync(client, new XahauTransaction[]
            {
                new OfferCreate { Account = low.Address, TakerPays = XahauAmount.Native(1_000_000), TakerGets = Usd(issuer, "1") },
                new OfferCreate { Account = high.Address, TakerPays = XahauAmount.Native(1_000_000), TakerGets = Usd(issuer, "1") },
            });

            JsonObject state = market.State.ToJson();
            JsonArray lines = state["lines"]!.AsArray();
            foreach (Party holder in new[] { low, high })
            {
                JsonNode line = lines.Single(one => new[] { one!["account"]!.GetValue<string>(), one["peer"]!.GetValue<string>() }
                    .Order().SequenceEqual(new[] { holder.Address, issuer.Address }.Order()))!;
                RippleStateEntry entry = await BinaryAsync<RippleStateEntry>(
                    client, market, LedgerIds.RippleState(holder.Address, issuer.Address, "USD"));
                AssertLine(entry, line);
                Assert.IsNotNull(entry.LockedBalance, "The case is about a locked line.");
                Assert.AreEqual(
                    RippleStateFlags.LowFreeze | RippleStateFlags.HighFreeze | RippleStateFlags.LowAuth | RippleStateFlags.HighAuth,
                    entry.EntryFlags & (RippleStateFlags.LowFreeze | RippleStateFlags.HighFreeze
                        | RippleStateFlags.LowAuth | RippleStateFlags.HighAuth));
                Assert.IsTrue(entry.LowQualityIn is not null || entry.HighQualityIn is not null);
            }

            foreach (JsonNode? account in state["accounts"]!.AsArray())
            {
                AccountRootEntry root = await BinaryAsync<AccountRootEntry>(
                    client, market, LedgerIds.AccountRoot(account!["account"]!.GetValue<string>()));
                Assert.IsTrue(root.Balance!.TryGetDrops(out long drops));
                Assert.AreEqual((ulong)drops, account["balance"]!.GetValue<ulong>());
                Assert.AreEqual(root.OwnerCount, account["owner_count"]!.GetValue<uint>());
                Assert.AreEqual(root.Sequence, account["sequence"]!.GetValue<uint>());
                Assert.AreEqual(
                    root.EntryFlags!.Value.HasFlag(AccountRootFlags.RequireAuth), account["require_auth"]!.GetValue<bool>());
                Assert.AreEqual(
                    root.EntryFlags!.Value.HasFlag(AccountRootFlags.DefaultRipple), account["default_ripple"]!.GetValue<bool>());
            }

            // Proven absent by the answers of a node, which name the ledger in the request they repeat.
            CollectionAssert.Contains(
                state["absent"]!.AsArray().Select(one => one!.GetValue<string>()).ToArray(), $"Hook {low.Address}");
            Assert.AreEqual(0, state["unknown"]!.AsArray().Count, state.ToJsonString());
        }

        [TestMethod]
        public async Task TestIMarket_ReadsABookPastTheHundredOffersOfBookOffers()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party maker = parties[1];
            using Party taker = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, maker, new TrustSet { Account = maker.Address, LimitAmount = Usd(issuer, "1000") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = maker.Address, Amount = Usd(issuer, "500") });

            // One offer in the book of the other direction, which nothing crosses.
            await SendAsync(client, maker, new OfferCreate
            {
                Account = maker.Address,
                TakerPays = Usd(issuer, "10"),
                TakerGets = XahauAmount.Native(1_000_000),
            });
            string other = LedgerIds.Offer(maker.Address, (await AccountAsync(client, maker)).Sequence!.Value - 1);

            // 35 offers of a worse price first, then 70 of a better one: three pages of one directory, two of the other.
            uint first = (await AccountAsync(client, maker)).Sequence!.Value;
            List<XahauPendingTransaction> sent = new();
            for (uint i = 0; i < 105; i++)
            {
                XahauSignature signed = await SignAsync(client, maker.Key, new OfferCreate
                {
                    Account = maker.Address,
                    TakerPays = XahauAmount.Native(i < 35 ? 2_000_000 : 1_000_000),
                    TakerGets = Usd(issuer, "1"),
                    Sequence = first + i,
                });
                XahauSubmitResult result = await client.Submit(signed, XahauSubmitOptions.WithoutRecord).WaitAsync(RpcStand.Limit);
                Assert.IsTrue(result.EngineResult is "tesSUCCESS" or "terQUEUED", result.Advice);
                sent.Add(result.Pending);
            }

            foreach (XahauPendingTransaction pending in sent)
                await client.WaitForOutcome(pending).WaitAsync(RpcStand.Limit);

            string[] expected = Enumerable.Range(35, 70).Concat(Enumerable.Range(0, 35))
                .Select(i => LedgerIds.Offer(maker.Address, first + (uint)i))
                .ToArray();
            OfferCreate buy = new()
            {
                Account = taker.Address,
                TakerPays = Usd(issuer, "1"),
                TakerGets = XahauAmount.Native(1_000_000),
            };

            // A book_offers answer shorter than asked: ledger_data from just before the directory shows the end.
            XahauMarket sell = await XahauMarket.LoadAsync(client, new XahauTransaction[]
            {
                new OfferCreate { Account = taker.Address, TakerPays = XahauAmount.Native(1), TakerGets = Usd(issuer, "1") },
            });
            BookPart one = sell.State.Book(MarketNeed.Book(XahauIssue.Issued("USD", issuer.Address), XahauIssue.Native))!;
            Assert.AreEqual(other, one.Offers.Single().Id.ToUpperInvariant());
            Assert.IsTrue(one.IsWhole);

            foreach (int depth in new[] { 103, 400 })
            {
                XahauMarket market = await XahauMarket.LoadAsync(client, [buy], new XahauMarketOptions { BookDepth = depth });

                BookPart book = market.State.Book(
                    MarketNeed.Book(XahauIssue.Native, XahauIssue.Issued("USD", issuer.Address)))!;
                CollectionAssert.AreEqual(
                    expected.Take(depth).ToArray(), book.Offers.Select(offer => offer.Id.ToUpperInvariant()).ToArray());
                Assert.AreEqual(depth == 400, book.IsWhole);
            }
        }

        // The object of the ledger of the market, read from its bytes.
        private static async Task<T> BinaryAsync<T>(IXahauClient client, XahauMarket market, string index)
            where T : XahauLedgerEntry
        {
            LedgerEntryRequest request = new()
            {
                Selector = XahauLedgerEntrySelector.Index(index),
                Binary = true,
                Ledger = XahauLedgerSpecifier.Hash(market.Base.Hash),
            };
            return (T)(await RpcStand.CallAsync<LedgerEntryResponse>(client, request)).Result.Entry!;
        }

        // A line of the state, seen from one of its accounts, against the entry, written from the side of its low one.
        private static void AssertLine(RippleStateEntry entry, JsonNode line)
        {
            bool isLow = entry.LowLimit!.Issuer == line["account"]!.GetValue<string>();
            RippleStateFlags flags = entry.EntryFlags!.Value;
            decimal Read(string name) => line[name] is JsonNode value
                ? decimal.Parse(value.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture)
                : 0m;
            static decimal Value(XahauAmount? amount)
            {
                if (amount is null)
                    return 0m;
                Assert.IsTrue(amount.TryGetDecimal(out decimal value));
                return value;
            }

            bool Flag(RippleStateFlags low, RippleStateFlags high) => flags.HasFlag(isLow ? low : high);
            bool Peer(RippleStateFlags low, RippleStateFlags high) => flags.HasFlag(isLow ? high : low);
            void Same(string name, bool expected) => Assert.AreEqual(expected, line[name]!.GetValue<bool>(), name);

            Assert.AreEqual(isLow ? Value(entry.Balance) : -Value(entry.Balance), Read("balance"), "balance");
            Assert.AreEqual(isLow ? Value(entry.LockedBalance) : -Value(entry.LockedBalance), Read("locked"), "locked");
            Assert.AreEqual(Value(isLow ? entry.LowLimit : entry.HighLimit), Read("limit"), "limit");
            Assert.AreEqual(Value(isLow ? entry.HighLimit : entry.LowLimit), Read("peer_limit"), "peer_limit");
            Assert.AreEqual((isLow ? entry.LowQualityIn : entry.HighQualityIn) ?? 0, line["quality_in"]!.GetValue<uint>());
            Assert.AreEqual((isLow ? entry.LowQualityOut : entry.HighQualityOut) ?? 0, line["quality_out"]!.GetValue<uint>());
            Assert.AreEqual((isLow ? entry.HighQualityIn : entry.LowQualityIn) ?? 0, line["peer_quality_in"]!.GetValue<uint>());
            Assert.AreEqual((isLow ? entry.HighQualityOut : entry.LowQualityOut) ?? 0, line["peer_quality_out"]!.GetValue<uint>());
            Same("frozen_by_account", Flag(RippleStateFlags.LowFreeze, RippleStateFlags.HighFreeze));
            Same("frozen_by_peer", Peer(RippleStateFlags.LowFreeze, RippleStateFlags.HighFreeze));
            Same("authorized", Flag(RippleStateFlags.LowAuth, RippleStateFlags.HighAuth));
            Same("peer_authorized", Peer(RippleStateFlags.LowAuth, RippleStateFlags.HighAuth));
            Same("no_ripple", Flag(RippleStateFlags.LowNoRipple, RippleStateFlags.HighNoRipple));
            Same("peer_no_ripple", Peer(RippleStateFlags.LowNoRipple, RippleStateFlags.HighNoRipple));
            Same("reserve", Flag(RippleStateFlags.LowReserve, RippleStateFlags.HighReserve));
            Same("peer_reserve", Peer(RippleStateFlags.LowReserve, RippleStateFlags.HighReserve));
        }
    }
}
