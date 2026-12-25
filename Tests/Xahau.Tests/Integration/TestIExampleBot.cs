using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using static Xahau.Tests.Integration.ExampleProcess;

namespace Xahau.Tests.Integration
{
    /// <summary>The bot of <c>Examples/Xahau.Bot</c> against the stand.</summary>
    [TestClass]
    public class TestIExampleBot
    {
        [TestMethod]
        public async Task TestIExampleBot_RecordsEveryPaymentAlsoAfterALostConnectionAndARestart()
        {
            TestAccount[] accounts = await Task.WhenAll(
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount registry, TestAccount bot, TestAccount payer) = (accounts[0], accounts[1], accounts[2]);
            DirectoryInfo state = Directory.CreateTempSubdirectory("xahau-bot");
            using CuttableProxy proxy = new(XahauStand.WebSocketUrl);
            string[] Watch(params string[] more) =>
                ["--hook", registry.Address, "--network", "mainnet", "--server", proxy.Url, "--state", state.FullName, .. more];

            // The stand has the id of the main network, where the bot installs nothing. TestUExamples has its install.
            await HookFixtures.InstallAsync(registry.Address, registry.Secret, HookFixture.State);
            string output;

            using (ExampleProcess running = Start("Bot", bot.Secret, Watch()))
            {
                await running.WaitForAsync("watching");
                string first = await PayAsync(payer, bot);
                await running.WaitForAsync($"recorded: {first}, 1 XAH from {payer.Address}");

                proxy.Cut();
                await running.WaitForAsync("disconnected");
                string missed = await PayAsync(payer, bot);
                proxy.Restore();
                await running.WaitForAsync($"recorded: {missed}");

                await running.InterruptAsync();
            }

            // Paid while the bot was not running.
            string whileDown = await PayAsync(payer, bot);
            output = await RunAsync("Bot", bot.Secret, 0, null, Watch("--max", "1"));
            StringAssert.Contains(output, $"recorded: {whileDown}");

            // Without the file of the cursor the same ledgers are read again, and the state says what is done. The payment
            // that funded the bot is among them: it was made before the bot first ran, so it is recorded now.
            string next = await PayAsync(payer, bot);
            foreach (FileInfo cursor in state.GetFiles())
                cursor.Delete();
            output = await RunAsync("Bot", bot.Secret, 0, null, Watch("--from", "3", "--max", "2"));
            StringAssert.Contains(output, $"already recorded: {whileDown}");
            StringAssert.Contains(output, $"recorded: {next}");

            // What the README says removes the hook: the account then takes a payment again.
            await RpcStand.SubmitAsync(registry, "SetHook", new JsonObject
            {
                ["Hooks"] = new JsonArray(new JsonObject { ["Hook"] = new JsonObject { ["CreateCode"] = "", ["Flags"] = 1 } }),
            });
            await PayAsync(payer, registry);

            state.Delete(recursive: true);
        }

        /// <summary>Pays 1 XAH and gives the hash, after the ledger with it is validated.</summary>
        private static async Task<string> PayAsync(TestAccount from, TestAccount to)
        {
            JsonNode paid = await RpcStand.SubmitAsync(
                from, "Payment", new JsonObject { ["Destination"] = to.Address, ["Amount"] = "1000000" });
            return RpcStand.HashOf(paid);
        }
    }
}
