using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// <c>ClaimReward</c> of XAH needs the reward hook of the genesis account, which only the public networks have. This runs
    /// against the test network, with an account from its faucet, when the variable <c>XAHAU_TESTNET</c> is 1: by hand, with the
    /// workflow <c>devnet-coverage.yml</c>. In CI it is skipped.
    /// </summary>
    [TestClass]
    public class TestITestnetReward
    {
        private const string Genesis = RpcStand.Genesis;
        private const string Faucet = "https://xahau-test.net/accounts";
        private const string Node = "wss://xahau-test.net";

        [TestMethod]
        public async Task TestIClaimReward_OfXahIsTakenByTheRewardHookOfTheTestNetwork()
        {
            if (Environment.GetEnvironmentVariable("XAHAU_TESTNET") != "1")
                Assert.Inconclusive("Set XAHAU_TESTNET=1 to use the public test network of Xahau.");

            using LedgerKey key = LedgerKey.FromEntropy(RandomNumberGenerator.GetBytes(16), "ed25519");
            string address = key.DerivedAddress;
            using (HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) })
            {
                // Without a body the faucet makes an account of its own; with a destination it funds that one.
                using HttpResponseMessage funded =
                    await http.PostAsJsonAsync(Faucet, new JsonObject { ["destination"] = address });
                Assert.IsTrue(funded.IsSuccessStatusCode, $"{funded.StatusCode}: {await funded.Content.ReadAsStringAsync()}");
            }
            await using XahauClient client = new(Node, XahauNetwork.Testnet);
            await client.Connect().WaitAsync(RpcStand.Limit);
            await WaitForAccountAsync(client, address);
            XahauWallet wallet = new(key, XahauNetwork.Testnet);
            ClaimReward claim = new() { Account = address, Issuer = Genesis };

            XahauTransactionResponse first = (await client.SubmitAndWait(claim, wallet, XahauSubmitOptions.WithoutRecord)).Transaction;

            Assert.AreEqual("tesSUCCESS", first.Result);
            Assert.IsTrue(first.Meta!.HookExecutions!.Any(execution => execution.HookAccount == Genesis));
            AccountRootEntry started = await AccountAsync(client, address);
            Assert.AreEqual(first.LedgerIndex, started.RewardLgrFirst);
            Assert.IsNotNull(started.RewardTime);

            // The reward hook asks for a wait between two claims, and the refusal costs the fee.
            XahauTransactionFailedException early = await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(
                () => client.SubmitAndWait(claim, wallet, XahauSubmitOptions.WithoutRecord));
            Assert.AreEqual("tecHOOK_REJECTED", early.EngineResult);
            Assert.IsTrue(early.ReachedLedger);
            Assert.AreEqual(started.RewardLgrFirst, (await AccountAsync(client, address)).RewardLgrFirst);

            await client.SubmitAndWait(
                new ClaimReward { Account = address, TypeFlags = ClaimRewardFlags.tfOptOut }, wallet,
                XahauSubmitOptions.WithoutRecord);
            AccountRootEntry left = await AccountAsync(client, address);
            Assert.IsNull(left.RewardLgrFirst);
            Assert.IsNull(left.RewardTime);
        }

        private static async Task WaitForAccountAsync(IXahauClient client, string address)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(90);
            while (true)
            {
                try
                {
                    await AccountAsync(client, address);
                    return;
                }
                catch (XahauNodeException e) when (e.Error == "entryNotFound" && DateTime.UtcNow < limit)
                {
                    await Task.Delay(2000);
                }
            }
        }

        private static async Task<AccountRootEntry> AccountAsync(IXahauClient client, string address)
        {
            LedgerEntryRequest request = new()
            {
                Selector = XahauLedgerEntrySelector.AccountRoot(address),
                Ledger = XahauLedgerSpecifier.Validated,
            };
            return (AccountRootEntry)(await client.Request<LedgerEntryResponse>(request).WaitAsync(RpcStand.Limit)).Result.Entry!;
        }
    }
}
