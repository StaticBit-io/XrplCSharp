using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Wallet;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// The accounts of the scenes of one test, and what is done to them before a quote. Each step of a case sends
    /// everything it can into one ledger: a test waits for a ledger and not for a transaction.
    /// </summary>
    /// <remarks>
    /// The accounts are new on every call, so that a scene that is built again starts from nothing. They have 50 XAH.
    /// </remarks>
    internal sealed class QuoteWorld(IXahauClient client) : IDisposable
    {
        /// <summary>A limit above everything that a case moves.</summary>
        private const string Limit = "100000000000000000";

        /// <summary>What holders of a case have where the number is to have 16 digits.</summary>
        internal const string Held = "1234.567890123457";

        // Funded ahead, so that a scene that is built again does not wait for the ledger of its funding.
        private static readonly ConcurrentQueue<Task<TestAccount>> Accounts = new();
        private static readonly ConcurrentQueue<Task<TestAccount>> Issuers = new();

        private readonly List<Party> _parties = new();

        public void Dispose()
        {
            foreach (Party party in _parties)
                party.Dispose();
        }

        /// <summary>New funded accounts.</summary>
        internal Task<Party[]> AccountsAsync(int count) => TakeAsync(Accounts, count, FundAsync);

        /// <summary>A new funded account that lets its tokens ripple, set before any of its lines is made.</summary>
        internal async Task<Party> IssuerAsync() => (await TakeAsync(Issuers, 1, IssuerAccountAsync))[0];

        /// <summary>
        /// Sends the transactions and waits until all of them are in validated ledgers, each with <c>tesSUCCESS</c>. Those
        /// of one account are applied in the order given; those of different accounts in any order.
        /// </summary>
        /// <returns>The <c>Sequence</c> of each.</returns>
        internal async Task<uint[]> DoAsync(params (Party Sender, XahauTransaction Transaction)[] steps)
        {
            Dictionary<string, uint> sequences = new();
            uint[] used = new uint[steps.Length];
            List<(string Hash, XahauTransaction Transaction)> sent = new();
            for (int i = 0; i < steps.Length; i++)
            {
                (Party sender, XahauTransaction transaction) = steps[i];
                string account = transaction.Account;
                if (!sequences.TryGetValue(account, out uint sequence))
                {
                    JsonObject info = await XahauStand.CallAsync(
                        "account_info", new JsonObject { ["account"] = account, ["ledger_index"] = "current" });
                    sequence = info["account_data"]!["Sequence"]!.GetValue<uint>();
                }
                sequences[account] = sequence + 1;
                used[i] = sequence;

                XahauTransaction filled = transaction with
                {
                    Fee = XahauAmount.Native(QuoteStand.FeeDrops),
                    Sequence = sequence,
                    NetworkId = QuoteStand.NetworkId,
                };
                XahauSignature signed = new XahauWallet(sender.Key, client.Network, account).Sign(filled);
                JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = signed.Blob });
                string? result = answer["engine_result"]?.GetValue<string>();
                Assert.IsTrue(result is "tesSUCCESS" or "terQUEUED", $"{transaction} gave {answer.ToJsonString()}");
                sent.Add((signed.Hash, transaction));
            }

            DateTimeOffset deadline = DateTimeOffset.UtcNow + RpcStand.Limit;
            foreach ((string hash, XahauTransaction transaction) in sent)
            {
                XahauTransactionResponse? found;
                while ((found = await QuoteStand.TransactionAsync(client, hash)) is null)
                {
                    Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"{transaction} was not validated.");
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                }
                Assert.AreEqual("tesSUCCESS", found.Meta!.TransactionResult, transaction.ToString());
            }
            return used;
        }

        /// <summary>A line of each holder for each of the tokens, and what each holds on it.</summary>
        /// <param name="issuer">The issuer of all of them.</param>
        /// <param name="rate">Its transfer rate, or 0 for none.</param>
        /// <param name="currency">The currency.</param>
        /// <param name="holders">Who holds how much.</param>
        internal async Task IssueAsync(Party issuer, uint rate, string currency, params (Party Holder, string Value)[] holders)
        {
            List<(Party, XahauTransaction)> lines = holders
                .Select(one => (one.Holder, Trust(one.Holder, currency, issuer)))
                .ToList();
            if (rate != 0)
                lines.Add((issuer, new AccountSet { Account = issuer.Address, TransferRate = rate }));
            await DoAsync(lines.ToArray());
            await DoAsync(holders
                .Select(one => (issuer, (XahauTransaction)Pay(issuer, one.Holder, Token(currency, issuer, one.Value))))
                .ToArray());
        }

        /// <summary>An issuer with this rate, makers and a taker, each with 1234.567890123457 of its USD.</summary>
        internal async Task<(Party Issuer, Party[] Makers, Party Taker)> TradersAsync(uint rate, int makers)
        {
            Party issuer = await IssuerAsync();
            Party[] parties = await AccountsAsync(makers + 1);
            await IssueAsync(issuer, rate, "USD", parties.Select(party => (party, Held)).ToArray());
            return (issuer, parties[..makers], parties[makers]);
        }

        /// <summary>What a quote says of the line of a holder, as the holder sees it: before and after, 0 for no line.</summary>
        internal static (decimal Before, decimal After) Line(
            XahauQuote quote, Party holder, Party issuer, string currency = "USD")
        {
            XahauQuotedLine line = quote.Lines.Single(one =>
                new[] { one.Account, one.Peer }.Order().SequenceEqual(new[] { holder.Address, issuer.Address }.Order())
                && one.Currency is var code && (code == currency || code == Hex(currency))).SeenBy(holder.Address);
            return (Value(line.BalanceBefore), Value(line.Balance));
        }

        /// <summary>An amount as a number; 0 for none.</summary>
        internal static decimal Value(XahauAmount? amount)
        {
            if (amount is null)
                return 0;
            if (amount.TryGetDrops(out long drops))
                return drops;
            Assert.IsTrue(amount.TryGetDecimal(out decimal value), amount.ToString());
            return value;
        }

        private static string Hex(string currency)
            => new string('0', 24) + RpcStand.Hex(currency) + new string('0', 10);

        internal static XahauTransaction Trust(Party holder, string currency, Party issuer, string limit = Limit)
            => new TrustSet { Account = holder.Address, LimitAmount = Token(currency, issuer, limit) };

        internal static Payment Pay(Party from, Party to, XahauAmount amount)
            => new() { Account = from.Address, Destination = to.Address, Amount = amount };

        internal static OfferCreate Offer(
            Party owner, XahauAmount takerPays, XahauAmount takerGets, OfferCreateFlags? flags = null)
            => new() { Account = owner.Address, TakerPays = takerPays, TakerGets = takerGets, TypeFlags = flags };

        internal static XahauAmount Token(string currency, Party issuer, string value)
            => XahauAmount.Issued(currency, issuer.Address, value);

        internal static XahauAmount Usd(Party issuer, string value) => Token("USD", issuer, value);

        internal static XahauAmount Eur(Party issuer, string value) => Token("EUR", issuer, value);

        internal static XahauAmount Drops(long drops) => XahauAmount.Native(drops);

        private static Task<TestAccount> FundAsync() => XahauStand.FundAsync(50_000_000);

        private static async Task<TestAccount> IssuerAccountAsync()
        {
            TestAccount account = await FundAsync();
            await RpcStand.SubmitAsync(account, "AccountSet", new JsonObject
            {
                ["SetFlag"] = (uint)AccountSetAsfFlag.asfDefaultRipple,
            });
            return account;
        }

        // Takes what was made ahead, or makes it now, and then makes as many again for the next time.
        private async Task<Party[]> TakeAsync(
            ConcurrentQueue<Task<TestAccount>> ahead, int count, Func<Task<TestAccount>> make)
        {
            Task<TestAccount>[] taken = Enumerable.Range(0, count)
                .Select(_ => ahead.TryDequeue(out Task<TestAccount>? ready) ? ready : make())
                .ToArray();
            for (int i = 0; i < count; i++)
                ahead.Enqueue(make());

            Party[] parties = (await Task.WhenAll(taken)).Select(account => new Party(account)).ToArray();
            _parties.AddRange(parties);
            return parties;
        }
    }
}
