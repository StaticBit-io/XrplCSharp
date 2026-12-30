using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;
using Xrpl.Keypairs;

namespace Xahau.Tests
{
    /// <summary>What the samples of <see cref="QuoteSamples"/> refuse to do with their files, without a node.</summary>
    [TestClass]
    public class TestUOpenOrderFile
    {
        private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        [DataRow("one order", DisplayName = "one open order")]
        [DataRow("replace", DisplayName = "replacing two offers")]
        [DataRow("pay", DisplayName = "paying once")]
        public async Task TestUQuoteSample_ASecondStartIsRefusedWhileTheFirstHoldsTheFolder(string program)
        {
            string folder = Directory.CreateTempSubdirectory("xahau-open-order").FullName;
            try
            {
                string file = Path.Combine(folder, "order.json");
                // Unreadable: a start that read before it asked for the lock would fail on this instead.
                File.WriteAllText(Path.Combine(folder, "order.json"), "not a record");
                using LedgerKey key = LedgerKey.FromSeed(XrplKeypairs.GenerateSeed());
                XahauWallet wallet = new(key, XahauNetwork.Testnet);
                await using XahauClient client = new("ws://localhost:1", XahauNetwork.Testnet);
                AutofillOptions options = AutofillOptions.SignedBy(key);
                XahauAmount usd = XahauAmount.Issued("USD", Issuer, "10");
                OfferCreate offer = new() { Account = wallet.Account, TakerPays = usd, TakerGets = XahauAmount.Xah(1m) };
                Payment order = new() { Account = wallet.Account, Destination = Issuer, Amount = usd };

                using FileStream first = new(
                    program == "one order" ? file + ".lock" : Path.Combine(folder, "lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

                await Assert.ThrowsAsync<IOException>(() => program switch
                {
                    "one order" => QuoteSamples.OneOpenOrderAsync(
                        client, wallet, usd, 1, file, (_, _, _) => throw new AssertFailedException("nothing is sent"),
                        options, CancellationToken.None),
                    "replace" => QuoteSamples.ReplaceOpenOffersAsync(
                        client, wallet, offer, offer, 1, 2, options, folder),
                    _ => QuoteSamples.PayOnceAsync(client, wallet, order, XahauAmount.Xah(1m), options, folder),
                });
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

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
