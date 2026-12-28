using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using Xrpl.AddressCodec;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// Hooks that run after the engine, of accounts that let their hooks collect (<c>asfTshCollect</c>), against the stand.
    /// </summary>
    [TestClass]
    public class TestIQuoteHooksAfter
    {
        private static readonly HookMask All = HookMask.RunOnAllExcept(XahauTransactionType.SetHook);

        [TestMethod]
        public async Task TestIQuote_CollectingHooksTakeTheirFeeAndAreNamed()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? gateway = null;
            Party? seller = null;
            long fee = 0;

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party owner, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (owner, "10"), (taker, "1"));
                uint made = (await world.DoAsync((owner, Offer(owner, Drops(4_000_000), Usd(issuer, "8")))))[0];
                await CollectAsync(world, issuer, HookFixtures.Create(HookFixture.Count, All, collect: true));
                await CollectAsync(world, owner, HookFixtures.Create(HookFixture.Count, All, collect: true));
                (gateway, seller) = (issuer, owner);
                fee = await CountFeeAsync();

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel))],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(owner, made), XahauOfferChange.TakenInPart)) with
                        {
                            Uncertain = [owner.Address, issuer.Address],
                        },
                    ],
                    quotes => { });
            },
            // The result, the lines and the offer are as quoted. What a quote does not say of the two is all that differs.
            quote => [],
            (quote, transaction) =>
            {
                Assert.IsTrue(fee > 0);
                // The owner got the XAH of the offer and paid for its hook, the issuer only paid.
                (JsonElement before, JsonElement after) = Root(transaction, seller!);
                Assert.AreEqual(1_000_000 - fee, BalanceIn(after) - BalanceIn(before), "the owner");
                Assert.AreEqual(Count(before) + 1, Count(after), "the entry of the owner");
                XahauQuotedAccount quoted = quote.Accounts.Single(one => one.Account == seller!.Address);
                Assert.AreEqual(Value(quoted.Balance) - fee, BalanceIn(after));
                (before, after) = Root(transaction, gateway!);
                Assert.AreEqual(fee, BalanceIn(before) - BalanceIn(after), "the issuer");
                Assert.AreEqual(Count(before) + 1, Count(after), "the entry of the issuer");
            });
        }

        [TestMethod]
        public async Task TestIQuote_ASecondTransactionOfAnAccountThatCollectedIsNotExact()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? gateway = null;
            Party? seller = null;
            Party? euros = null;
            string offer = "";
            long fee = 0;

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4);
                (Party owner, Party taker, Party maker, Party sink) = (parties[0], parties[1], parties[2], parties[3]);
                await world.IssueAsync(issuer, 0, "USD", (owner, "10"), (taker, "1"));
                await world.IssueAsync(issuer, 0, "EUR", (owner, "1"), (maker, "10"));
                uint made = (await world.DoAsync((owner, Offer(owner, Drops(4_000_000), Usd(issuer, "8")))))[0];
                uint sells = (await world.DoAsync((maker, Offer(maker, Drops(4_000_000), Eur(issuer, "8")))))[0];
                await CollectAsync(world, issuer, HookFixtures.Create(HookFixture.Count, All, collect: true));
                // Only what others send: its own transaction runs no hook.
                await CollectAsync(world, owner, HookFixtures.Create(
                    HookFixture.Count,
                    HookTriggers.ByDirection(All, HookMask.RunOn(XahauTransactionType.Invoke)), collect: true));
                // Two lines, an offer and a hook.
                Assert.AreEqual(4u, await world.OwnerCountAsync(owner));
                await world.LeaveAsync(owner, FeeDrops + Reserve(4), sink);
                (gateway, seller, euros, offer) = (issuer, owner, maker, Id(maker, sells));
                fee = await CountFeeAsync();

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel)),
                        // It sells the 1000000 drops it has just got.
                        (owner, Offer(owner, Eur(issuer, "2"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(owner, made), XahauOfferChange.TakenInPart)) with
                        {
                            Uncertain = [owner.Address, issuer.Address],
                        },
                        Expect.Offer(true, Drops(1_000_000), (offer, XahauOfferChange.TakenInPart)) with
                        {
                            Reservations = [Reservation(XahauReservationKind.StateNotExact, owner)],
                            Uncertain = [owner.Address, issuer.Address],
                        },
                    ],
                    quotes => { });
            },
            quote =>
            [
                $"account {euros!.Address} Balance",
                LineName(gateway!, seller!, "EUR") + " Balance",
                LineName(gateway!, euros!, "EUR") + " Balance",
                $"offer {offer} TakerPays", $"offer {offer} TakerGets", $"offer {offer} Paid", $"offer {offer} Received",
                "Spent",
                "Received",
            ],
            // The hook took its fee and raised the reserve by 200000 drops after the first one.
            (quote, transaction) =>
            {
                (JsonElement before, JsonElement after) = Root(transaction, seller!);
                Assert.AreEqual(800_000 - fee, BalanceIn(before) - BalanceIn(after) - FeeDrops);
            });
        }

        [TestMethod]
        public async Task TestIQuote_AccountsThatTheNodeDoesNotChargeAreNotNamed()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4);
                // Without lsfTshCollect; without hsfCOLLECT; and with both, whose line the crossing deletes.
                (Party closed, Party strong, Party leaving, Party taker) = (parties[0], parties[1], parties[2], parties[3]);
                await world.IssueAsync(issuer, 0, "USD", (closed, "10"), (strong, "10"), (taker, "1"));
                await world.DoAsync((leaving, NoRippleLine(leaving, issuer, "100")));
                await world.DoAsync((issuer, Pay(issuer, leaving, Usd(issuer, "2"))));
                uint first = (await world.DoAsync((closed, Offer(closed, Drops(1_000_000), Usd(issuer, "2")))))[0];
                uint second = (await world.DoAsync((strong, Offer(strong, Drops(1_000_010), Usd(issuer, "2")))))[0];
                uint third = (await world.DoAsync((leaving, Offer(leaving, Drops(1_000_020), Usd(issuer, "2")))))[0];
                // With no limit and nothing on it, the line of this one is as if it were not there.
                await world.DoAsync((leaving, NoRippleLine(leaving, issuer, "0")));
                await HookFixtures.InstallAsync(
                    closed.Address, world.Secret(closed), HookFixtures.Create(HookFixture.Count, All, collect: true));
                await CollectAsync(world, strong, HookFixtures.Create(HookFixture.Count, All));
                await CollectAsync(world, leaving, HookFixtures.Create(HookFixture.Count, All, collect: true));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "6"), Drops(3_200_000), OfferCreateFlags.tfImmediateOrCancel))],
                    [
                        Expect.Offer(true, Drops(3_000_030),
                            (Id(closed, first), XahauOfferChange.Taken),
                            (Id(strong, second), XahauOfferChange.Taken),
                            (Id(leaving, third), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        XahauQuotedLine line = quotes[0].Lines.Single(
                            one => one.Account == leaving.Address || one.Peer == leaving.Address);
                        Assert.IsNull(line.SeenBy(leaving.Address).Balance, "the line is deleted");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AWriteByAGrantIsNamedForNobody()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party? granting = null;

            await HookDivergesAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party other) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "10"), (taker, "1"));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(4_000_000), Usd(issuer, "8")))))[0];
                // The other account lets this hook of the issuer write its state. Its own hook never runs here.
                await HookFixtures.InstallAsync(
                    other.Address, world.Secret(other),
                    HookFixtures.Create(
                        HookFixture.Accept, HookMask.RunOn(XahauTransactionType.Invoke),
                        grants:
                        [
                            new HookGrant
                            {
                                HookHash = HookHashes.OfCode(HookFixture.Foreign.Code),
                                Authorize = issuer.Address,
                            },
                        ]));
                await CollectAsync(world, issuer, HookFixtures.Create(HookFixture.Foreign, All, collect: true));
                granting = other;

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel)
                            with
                            {
                                HookParameters =
                                [
                                    new HookParameter
                                    {
                                        HookParameterName = "41",
                                        HookParameterValue = Convert.ToHexString(
                                            XrplCodec.DecodeAccountID(other.Address)),
                                    },
                                ],
                            }),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made), XahauOfferChange.TakenInPart)) with
                        {
                            Uncertain = [issuer.Address],
                        },
                    ],
                    quotes =>
                    {
                        Assert.IsFalse(quotes[0].UncertainAccounts.Contains(other.Address));
                        quotes[0].RequireSuccess();
                    });
            },
            // The account that gave the grant is not one of the transaction.
            quote => [$"account {granting!.Address}"],
            (quote, transaction) =>
            {
                (JsonElement before, JsonElement after) = Root(transaction, granting!);
                Assert.AreEqual(Count(before) + 1, Count(after), "the entry");
            });
        }

        // A line of a holder in its default state but for its limit: with no limit and nothing on it, it is deleted.
        private static TrustSet NoRippleLine(Party holder, Party issuer, string limit) => new()
        {
            Account = holder.Address, LimitAmount = Usd(issuer, limit), TypeFlags = TrustSetFlags.tfSetNoRipple,
        };

        // Lets the hooks of an account collect, and installs them.
        private static async Task CollectAsync(QuoteWorld world, Party party, SetHookEntry hook)
        {
            await world.DoAsync(
                (party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfTshCollect }));
            await HookFixtures.InstallAsync(party.Address, world.Secret(party), hook);
        }

        // What a run of count costs, as its definition says.
        private static async Task<long> CountFeeAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger_entry", new JsonObject
            {
                ["hook_definition"] = HookHashes.OfCode(HookFixture.Count.Code), ["ledger_index"] = "validated",
            });
            return long.Parse(answer["node"]!["Fee"]!.GetValue<string>());
        }

        // The root of an account before and after a transaction. A field that did not change is not among those before.
        private static (JsonElement Before, JsonElement After) Root(XahauTransactionResponse transaction, Party party)
        {
            AffectedNode node = transaction.Meta!.AffectedNodes!.Single(one => one.LedgerEntryTypeName == "AccountRoot"
                && one.FinalFields!.Json.GetProperty("Account").GetString() == party.Address);
            JsonElement after = node.FinalFields!.Json;
            JsonObject before = JsonNode.Parse(after.GetRawText())!.AsObject();
            foreach (JsonProperty changed in node.PreviousFields!.Json.EnumerateObject())
                before[changed.Name] = JsonNode.Parse(changed.Value.GetRawText());
            return (JsonSerializer.SerializeToElement(before), after);
        }

        private static long BalanceIn(JsonElement root) => long.Parse(root.GetProperty("Balance").GetString()!);

        private static uint Count(JsonElement root)
            => root.TryGetProperty("OwnerCount", out JsonElement count) ? count.GetUInt32() : 0;

        // As the comparison names a line: the low account first, which is the one with the smaller id.
        private static string LineName(Party one, Party two, string currency)
        {
            string code = new string('0', 24) + RpcStand.Hex(currency) + new string('0', 10);
            Party[] ordered = new[] { one, two }
                .OrderBy(party => Convert.ToHexString(XrplCodec.DecodeAccountID(party.Address)), StringComparer.Ordinal)
                .ToArray();
            return $"line {ordered[0].Address} {ordered[1].Address} {code}";
        }
    }
}
