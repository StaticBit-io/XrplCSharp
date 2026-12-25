using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary><c>Invoke</c> made with the class of the library, against the hook that writes its state.</summary>
    [TestClass]
    public class TestIInvoke
    {
        private const int BlobBytes = 1000;

        [TestMethod]
        public async Task TestIInvoke_CallsTheHookOfTheDestinationWithItsParameters()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, HookFixture.State);
            using Party sender = new(accounts[0]);
            using Party hooked = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            byte[] key = "invoke"u8.ToArray();
            Invoke invoke = new()
            {
                Account = sender.Address,
                Destination = hooked.Address,
                Blob = new string('A', BlobBytes * 2),
                DestinationTag = 7,
                // A bit that no other type takes.
                Flags = 4,
                HookParameters = [Parameter(key)],
            };

            InvokeResponse sent = (InvokeResponse)(await SendAsync(client, sender, invoke))!;

            Assert.AreEqual(invoke.Blob, sent.Blob);
            Assert.AreEqual(4u, sent.Flags);
            Assert.IsTrue(sent.Fee!.TryGetDrops(out long fee));
            Assert.IsTrue(fee > BlobBytes, $"Each byte of the blob costs a drop: {fee}.");
            HookExecution execution = sent.Meta!.HookExecutions!.Single();
            Assert.AreEqual(hooked.Address, execution.HookAccount);
            Assert.IsTrue(execution.IsAccepted);
            Assert.AreEqual(Convert.ToHexString(key), (await StateAsync(client, hooked, key))!.HookStateData);

            // Without the parameter the hook refuses.
            await SendAsync(client, sender, invoke with { HookParameters = null }, "tecHOOK_REJECTED");
            await SendAsync(client, sender, invoke with { Destination = Nobody }, "tecNO_TARGET");
        }

        [TestMethod]
        public async Task TestIInvoke_WithoutADestinationCallsTheHookOfTheSender()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.State);
            using Party hooked = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            byte[] key = "own"u8.ToArray();

            await SendAsync(client, hooked, new Invoke { Account = hooked.Address, HookParameters = [Parameter(key)] });

            Assert.AreEqual(Convert.ToHexString(key), (await StateAsync(client, hooked, key))!.HookStateData);
        }

        private static HookParameter Parameter(byte[] key)
            => new() { HookParameterName = Convert.ToHexString("K"u8), HookParameterValue = Convert.ToHexString(key) };

        /// <summary>The node pads a short key with zeros on the left.</summary>
        private static Task<HookStateEntry?> StateAsync(IXahauClient client, Party hooked, byte[] key)
            => EntryAsync<HookStateEntry>(
                client,
                XahauLedgerEntrySelector.HookState(
                    hooked.Address, Convert.ToHexString(key).PadLeft(64, '0'), HookFixtures.Namespace));
    }
}
