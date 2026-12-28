using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Wallet;

using Xrpl.Core;
using Xrpl.Keypairs;

namespace Xahau.Tests
{
    /// <summary>The file of <see cref="QuoteSamples.OneOpenOrderAsync"/> belongs to one token and one account.</summary>
    [TestClass]
    public class TestUOpenOrderFile
    {
        private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        [DataRow("EUR", false, DisplayName = "another token")]
        [DataRow("USD", true, DisplayName = "an order of another account")]
        public async Task TestUOneOpenOrder_TheFileOfAnotherPurchaseIsRefusedBeforeAnythingIsAsked(
            string currency, bool hasOrder)
        {
            string folder = Directory.CreateTempSubdirectory("xahau-open-order").FullName;
            try
            {
                string file = Path.Combine(folder, "order.json");
                XahauPendingTransaction? pending = hasOrder
                    ? new XahauPendingTransaction(new string('A', 64), 21338, 10, 1, null) { Account = Issuer }
                    : null;
                string stored = JsonSerializer.Serialize(new OpenOrder(currency, Issuer, 10, pending));
                File.WriteAllText(file, stored);
                using LedgerKey key = LedgerKey.FromSeed(XrplKeypairs.GenerateSeed());
                // Never connected: a request would fail with another exception.
                await using XahauClient client = new("ws://localhost:1", XahauNetwork.Testnet);

                InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => QuoteSamples.OneOpenOrderAsync(
                        client, new XahauWallet(key, XahauNetwork.Testnet), XahauAmount.Issued("USD", Issuer, "10"), 1,
                        file, (_, _, _) => throw new AssertFailedException("nothing is sent"),
                        AutofillOptions.SignedBy(key), CancellationToken.None));

                StringAssert.Contains(refused.Message, "another token or account");
                Assert.AreEqual(stored, File.ReadAllText(file));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
