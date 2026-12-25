using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// An account whose transactions are made with the classes of the library, filled in by its autofill and signed by its
    /// wallet. Dispose it, because it has a key.
    /// </summary>
    internal sealed class Party : IDisposable
    {
        internal Party(TestAccount account)
        {
            Address = account.Address;
            Key = LedgerKey.FromSeed(account.Secret);
        }

        internal string Address { get; }

        /// <summary>The master key.</summary>
        internal LedgerKey Key { get; }

        public void Dispose() => Key.Dispose();
    }

    /// <summary>What the tests of the classes for sending share.</summary>
    internal static class RequestStand
    {
        /// <summary>An address that has no account on the stand.</summary>
        internal static string Nobody { get; } = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519").DerivedAddress;

        /// <summary>A new address that has no account on the stand.</summary>
        internal static string NewAddress() => LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519").DerivedAddress;

        /// <summary>New accounts with 50 XAH each.</summary>
        internal static async Task<Party[]> PartiesAsync(int count)
            => (await Task.WhenAll(Enumerable.Range(0, count).Select(_ => XahauStand.FundAsync(50_000_000))))
                .Select(account => new Party(account)).ToArray();

        internal static XahauAmount Usd(Party issuer, string value) => XahauAmount.Issued("USD", issuer.Address, value);

        /// <summary>
        /// Fills in, signs and submits a transaction of a party with its master key, and waits until it is in a validated ledger.
        /// </summary>
        /// <param name="client">The client.</param>
        /// <param name="sender">The party. The transaction has to be of its account.</param>
        /// <param name="transaction">The transaction.</param>
        /// <param name="expected">The result it has to have.</param>
        /// <returns>The transaction as the ledger has it, or <c>null</c> when it is in none.</returns>
        internal static Task<XahauTransactionResponse?> SendAsync(
            IXahauClient client, Party sender, XahauTransaction transaction, string expected = "tesSUCCESS")
            => SendAsync(client, sender.Key, transaction, expected);

        /// <summary>The same, signed with any key of the account.</summary>
        internal static async Task<XahauTransactionResponse?> SendAsync(
            IXahauClient client, LedgerKey key, XahauTransaction transaction, string expected = "tesSUCCESS")
            => await SubmitAsync(client, await SignAsync(client, key, transaction), expected);

        /// <summary>The same, signed by several accounts.</summary>
        internal static async Task<XahauTransactionResponse?> SendAsync(
            IXahauClient client, LedgerKey[] signers, XahauTransaction transaction, string expected = "tesSUCCESS")
        {
            XahauTransaction filled = await client.Autofill(transaction, AutofillOptions.MultisignedBy(signers.Length));
            string[] parts = signers.Select(key => new XahauWallet(key, client.Network).SignFor(filled).Blob).ToArray();
            return await SubmitAsync(client, XahauWallet.Combine(parts), expected);
        }

        internal static async Task<XahauSignature> SignAsync(IXahauClient client, LedgerKey key, XahauTransaction transaction)
            => new XahauWallet(key, client.Network, transaction.Account)
                .Sign(await client.Autofill(transaction, AutofillOptions.SignedBy(key)));

        /// <summary>
        /// Submits a signed transaction with the library and waits for its ledger, if it can reach one.
        /// </summary>
        /// <remarks>
        /// <c>Submit</c> and then <c>WaitForOutcome</c>, not <c>SubmitAndWait</c>: that one waits for the last ledger after a
        /// refusal that is not final, which the tests expect at once and which takes more than a minute here.
        /// </remarks>
        internal static async Task<XahauTransactionResponse?> SubmitAsync(
            IXahauClient client, XahauSignature signed, string expected)
        {
            XahauSubmitResult sent = await client.Submit(signed, XahauSubmitOptions.WithoutRecord).WaitAsync(RpcStand.Limit);
            if (!sent.EngineResult.StartsWith("tes", StringComparison.Ordinal)
                && !sent.EngineResult.StartsWith("tec", StringComparison.Ordinal)
                && sent.EngineResult != "terQUEUED")
            {
                Assert.AreEqual(expected, sent.EngineResult, sent.Advice);
                return null;
            }

            try
            {
                await client.WaitForOutcome(sent.Pending).WaitAsync(RpcStand.Limit);
            }
            catch (XahauTransactionFailedException e) when (e.ReachedLedger)
            {
                // A tec result is an expected one for some tests; the ledger is read below as after a success.
            }

            XahauTransactionResponse read = (await RpcStand.CallAsync<XahauTransactionResponse>(
                client, new TxRequest { Transaction = signed.Hash })).Result;
            Assert.AreEqual(expected, read.Result);
            return read;
        }

        /// <summary>
        /// Sends transactions of one account without waiting for a ledger in between, and then waits until the last one is
        /// validated. All of them have to succeed.
        /// </summary>
        internal static async Task SendAllAsync(IXahauClient client, Party sender, params XahauTransaction[] transactions)
        {
            foreach (XahauTransaction transaction in transactions[..^1])
            {
                XahauSignature signed = await SignAsync(client, sender.Key, transaction);
                XahauSubmitResult sent = await client.Submit(signed, XahauSubmitOptions.WithoutRecord).WaitAsync(RpcStand.Limit);
                Assert.AreEqual("tesSUCCESS", sent.EngineResult, sent.Advice);
            }
            await SendAsync(client, sender, transactions[^1]);
        }

        /// <summary>An object of the last validated ledger, or <c>null</c> when it is not there.</summary>
        internal static async Task<T?> EntryAsync<T>(IXahauClient client, XahauLedgerEntrySelector selector)
            where T : XahauLedgerEntry
        {
            LedgerEntryRequest request = new() { Selector = selector, Ledger = XahauLedgerSpecifier.Validated };
            try
            {
                return (T)(await RpcStand.CallAsync<LedgerEntryResponse>(client, request)).Result.Entry!;
            }
            catch (XahauNodeException e) when (e.Error == "entryNotFound")
            {
                return null;
            }
        }

        internal static async Task<AccountRootEntry> AccountAsync(IXahauClient client, Party party)
            => (await EntryAsync<AccountRootEntry>(client, XahauLedgerEntrySelector.AccountRoot(party.Address)))!;

        internal static Task<RippleStateEntry?> LineAsync(IXahauClient client, Party one, Party two)
            => EntryAsync<RippleStateEntry>(client, XahauLedgerEntrySelector.RippleState(one.Address, two.Address, "USD"));

        /// <summary>What a holder has of a token, whichever side of the line he is.</summary>
        internal static async Task<decimal> HeldAsync(IXahauClient client, Party holder, Party issuer)
        {
            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            Assert.IsTrue(line.Balance!.TryGetDecimal(out decimal balance));
            return line.LowLimit!.Issuer == holder.Address ? balance : -balance;
        }

        internal static async Task<long> DropsAsync(IXahauClient client, Party party)
        {
            Assert.IsTrue((await AccountAsync(client, party)).Balance!.TryGetDrops(out long drops));
            return drops;
        }
    }
}
