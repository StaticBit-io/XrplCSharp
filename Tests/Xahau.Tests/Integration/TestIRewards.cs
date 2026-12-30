using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// <c>ClaimReward</c> made with the class of the library. The stand has no reward hook on the genesis account, so the form
    /// for XAH is here only as what the node refuses; <see cref="TestITestnetReward"/> has the rest of it.
    /// </summary>
    [TestClass]
    public class TestIRewards
    {
        [TestMethod]
        public async Task TestIClaimReward_OfATokenStartsTheCountAndReachesTheHookOfTheIssuer()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party issuer = new(accounts[0]);
            using Party holder = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "1000") });
            Payment pay = new() { Account = issuer.Address, Destination = holder.Address, Amount = Usd(issuer, "40") };
            await SendAsync(client, issuer, pay);
            ClaimReward claim = new()
            {
                Account = holder.Address,
                Issuer = issuer.Address,
                ClaimCurrency = XahauIssue.Issued("USD", issuer.Address),
            };

            // No hook of the named account takes the claim.
            await SendAsync(client, holder, claim, "tecNO_TARGET");
            await HookFixtures.InstallAsync(accounts[0].Address, accounts[0].Secret, HookFixture.Accept);
            XahauTransactionResponse first = (await SendAsync(client, holder, claim))!;

            HookExecution execution = first.Meta!.HookExecutions!.Single();
            Assert.AreEqual(issuer.Address, execution.HookAccount);
            Assert.IsTrue(execution.IsAccepted);
            TrustLineReward started = await RewardAsync(client, holder, issuer);
            Assert.AreEqual(first.LedgerIndex, started.RewardLgrFirst);
            Assert.AreEqual(first.LedgerIndex, started.RewardLgrLast);
            Assert.IsNotNull(started.RewardTime);
            Assert.IsTrue(started.TrustLineRewardAccumulator!.TryGetDecimal(out decimal counted));
            Assert.AreEqual(0m, counted);

            // The count follows changes of the balance: what was held, times the ledgers since.
            XahauTransactionResponse changed = (await SendAsync(client, issuer, pay with { Amount = Usd(issuer, "1") }))!;
            TrustLineReward grown = await RewardAsync(client, holder, issuer);
            Assert.IsTrue(grown.TrustLineRewardAccumulator!.TryGetDecimal(out counted));
            Assert.AreEqual(40m * (changed.LedgerIndex!.Value - first.LedgerIndex!.Value), counted);

            // Claiming again drops what was counted, though this hook pays nothing.
            XahauTransactionResponse second = (await SendAsync(client, holder, claim))!;
            TrustLineReward again = await RewardAsync(client, holder, issuer);
            Assert.AreEqual(second.LedgerIndex, again.RewardLgrFirst);
            Assert.IsTrue(again.TrustLineRewardAccumulator!.TryGetDecimal(out counted));
            Assert.AreEqual(0m, counted);
            Assert.AreEqual(41m, await HeldAsync(client, holder, issuer));

            ClaimReward optOut = new()
            {
                Account = holder.Address,
                ClaimCurrency = claim.ClaimCurrency,
                TypeFlags = ClaimRewardFlags.tfOptOut,
            };
            XahauTransactionResponse left = (await SendAsync(client, holder, optOut))!;
            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            Assert.IsNull(line.LowReward);
            Assert.IsNull(line.HighReward);
            Assert.IsNull(left.Meta!.HookExecutions, "Without an Issuer no hook of the issuer is called.");
        }

        [TestMethod]
        public async Task TestIClaimReward_IsRefusedByTheHookOfTheIssuer()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party issuer = new(accounts[0]);
            using Party holder = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "1000") });
            await HookFixtures.InstallAsync(accounts[0].Address, accounts[0].Secret, HookFixture.Reject);

            XahauTransactionResponse refused = (await SendAsync(
                client,
                holder,
                new ClaimReward
                {
                    Account = holder.Address,
                    Issuer = issuer.Address,
                    ClaimCurrency = XahauIssue.Issued("USD", issuer.Address),
                },
                "tecHOOK_REJECTED"))!;

            Assert.AreEqual(issuer.Address, refused.Meta!.HookExecutions!.Single().HookAccount);
            Assert.IsTrue(refused.Fee!.TryGetDrops(out long fee));
            Assert.IsTrue(fee > 0, "The claim that was refused costs its fee.");
            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            Assert.IsNull(line.LowReward);
            Assert.IsNull(line.HighReward);
        }

        /// <summary>
        /// The node takes <c>tfFullyCanonicalSig</c> beside <c>tfOptOut</c> since fixRewardClaimFlags, and reads the
        /// transaction as a claim, not as the end of the count. Sent past the wallet, which refuses the pair.
        /// </summary>
        [TestMethod]
        public async Task TestIClaimReward_WithAFlagBesideOptOutIsAClaim()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party issuer = new(accounts[0]);
            using Party holder = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "1000") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = holder.Address,
                Amount = Usd(issuer, "40"),
            });
            await HookFixtures.InstallAsync(accounts[0].Address, accounts[0].Secret, HookFixture.Accept);
            ClaimReward claim = new()
            {
                Account = holder.Address,
                Issuer = issuer.Address,
                ClaimCurrency = XahauIssue.Issued("USD", issuer.Address),
                TypeFlags = ClaimRewardFlags.tfOptOut | ClaimRewardFlags.tfFullyCanonicalSig,
            };

            JsonNode withoutIssuer = await XahauStand.SubmitAsync((claim with { Issuer = null }).ToJson(), accounts[1].Secret);
            JsonNode answer = await XahauStand.SubmitAsync(claim.ToJson(), accounts[1].Secret);

            Assert.AreEqual("temMALFORMED", withoutIssuer["engine_result"]!.GetValue<string>(), withoutIssuer.ToJsonString());
            Assert.AreEqual("tesSUCCESS", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
            DateTime limit = DateTime.UtcNow + RpcStand.Limit;
            TrustLineReward? started = null;
            while (started is null)
            {
                Assert.IsTrue(DateTime.UtcNow < limit, "The claim started no count.");
                await Task.Delay(1000);
                RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
                started = line.LowLimit!.Issuer == holder.Address ? line.LowReward : line.HighReward;
            }
        }

        [TestMethod]
        public async Task TestIClaimReward_OfXahNeedsTheHookOfTheGenesisAccount()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, party, new ClaimReward { Account = party.Address, Issuer = RpcStand.Genesis }, "tecNO_TARGET");
            // Ending rewards that were never started succeeds, takes the fee and changes nothing.
            await SendAsync(client, party, new ClaimReward { Account = party.Address, TypeFlags = ClaimRewardFlags.tfOptOut });

            AccountRootEntry account = await AccountAsync(client, party);
            Assert.IsNull(account.RewardLgrFirst);
            Assert.IsNull(account.RewardAccumulator);
        }

        /// <summary>Sent past the wallet, which refuses another account than the genesis one.</summary>
        [TestMethod]
        public async Task TestIClaimReward_OfXahTakesNoOtherIssuer()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            ClaimReward claim = new() { Account = accounts[0].Address, Issuer = accounts[1].Address };

            JsonNode answer = await XahauStand.SubmitAsync(claim.ToJson(), accounts[0].Secret);

            Assert.AreEqual("temBAD_ISSUER", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        private static async Task<TrustLineReward> RewardAsync(IXahauClient client, Party holder, Party issuer)
        {
            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            return (line.LowLimit!.Issuer == holder.Address ? line.LowReward : line.HighReward)!;
        }
    }
}
