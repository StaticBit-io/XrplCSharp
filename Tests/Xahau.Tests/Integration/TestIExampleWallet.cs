using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using static Xahau.Tests.Integration.ExampleProcess;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// The wallet of <c>Examples/Xahau.Wallet</c> against the stand, which has the id of the main network: so every
    /// transfer asks before it sends.
    /// </summary>
    [TestClass]
    public class TestIExampleWallet
    {
        [TestMethod]
        public async Task TestIExampleWallet_SendsShowsAndFindsOutWhatBecameOfATransfer()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            (TestAccount issuer, TestAccount holder) = await RpcStand.IssuedAsync();
            string receiver = RequestStand.NewAddress();
            DirectoryInfo state = Directory.CreateTempSubdirectory("xahau-wallet");
            string[] node = ["--network", "mainnet", "--server", XahauStand.WebSocketUrl.ToString(), "--state", state.FullName];
            string[] Command(params string[] words) => [.. words, .. node];

            string output = await RunAsync("Wallet", null, 0, null, Command("balance", sender.Address));
            StringAssert.Contains(output, "XAH: 50 XAH");

            // Nothing leaves without a "yes".
            output = await RunAsync("Wallet", sender.Secret, 2, "no", Command("send", receiver, "10"));
            StringAssert.Contains(output, "Nothing was sent.");
            StringAssert.Contains(output, "fee:");

            output = await RunAsync("Wallet", sender.Secret, 0, "yes", Command("send", receiver, "10"));
            StringAssert.Contains(output, "succeeded");
            StringAssert.Contains(output, "delivered: 10 XAH");

            // Less than the reserve of an account: the ledger refuses it.
            output = await RunAsync("Wallet", sender.Secret, 1, "yes", Command("send", RequestStand.NewAddress(), "0.5"));
            StringAssert.Contains(output, "failed: tecNO_DST_INSUF_NATIVE");
            StringAssert.Contains(output, "the fee is taken");

            string[] usd = ["--currency", "USD", "--issuer", issuer.Address];
            output = await RunAsync("Wallet", holder.Secret, 2, "yes", Command(["send", sender.Address, "1", .. usd]));
            StringAssert.Contains(output, "has no trust line");

            output = await RunAsync("Wallet", issuer.Secret, 0, "yes", Command(["send", holder.Address, "1.5", .. usd]));
            StringAssert.Contains(output, $"delivered: 1.5 USD of {issuer.Address}");
            output = await RunAsync("Wallet", null, 0, null, Command("balance", holder.Address));
            StringAssert.Contains(output, $"token: 11.5 USD, line with {issuer.Address}");

            // The program dies while it waits. What it stored says what to look for, and it does not send again.
            uint before = await SequenceAsync(sender.Address);
            using (ExampleProcess killed = Start("Wallet", sender.Secret, Command("send", receiver, "2")))
            {
                await killed.AnswerAsync("yes");
                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMinutes(1);
                while (await SequenceAsync(sender.Address) == before)
                {
                    Assert.IsTrue(DateTimeOffset.UtcNow < deadline, killed.Output);
                    await Task.Delay(50);
                }
                killed.Kill();
            }
            Assert.AreEqual(1, state.GetFiles("*.pending.json").Length);
            output = await RunAsync("Wallet", sender.Secret, 2, "yes", Command("send", receiver, "2"));
            StringAssert.Contains(output, "Sending now could pay twice");
            output = await RunAsync("Wallet", null, 0, null, Command("resume", sender.Address));
            StringAssert.Contains(output, "succeeded");
            Assert.AreEqual(0, state.GetFiles("*.pending.json").Length);
            Assert.AreEqual(before + 1, await SequenceAsync(sender.Address));

            output = await RunAsync("Wallet", null, 0, null, Command("history", sender.Address));
            StringAssert.Contains(output, $"to {receiver} 2 XAH");
            StringAssert.Contains(output, "nothing delivered (asked: 0.5 XAH)");
            StringAssert.Contains(output, "End: ");
            output = await RunAsync("Wallet", null, 0, null, [.. Command("history", sender.Address), "--limit", "1"]);
            StringAssert.Contains(output, "Stopped after 1 transactions");

            // There is no faucet for this network, and a seed on the command line is refused without being repeated.
            output = await RunAsync("Wallet", null, 2, null, Command("faucet", sender.Address));
            StringAssert.Contains(output, "test network only");
            output = await RunAsync("Wallet", null, 2, null, Command("balance", sender.Secret));
            Assert.IsFalse(output.Contains(sender.Secret, StringComparison.Ordinal), output);

            state.Delete(recursive: true);
        }

        /// <summary>The next Sequence in the open ledger, which counts what has been submitted.</summary>
        private static async Task<uint> SequenceAsync(string account)
        {
            JsonObject answer = await XahauStand.CallAsync(
                "account_info", new JsonObject { ["account"] = account, ["ledger_index"] = "current" });
            return answer["account_data"]!["Sequence"]!.GetValue<uint>();
        }
    }
}
