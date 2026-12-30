using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Core;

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

        private const ulong Balance = 50_000_000;

        /// <summary>What holders of a case have where the number is to have 16 digits.</summary>
        internal const string Held = "1234.567890123457";

        // Funded ahead, so that a scene that is built again does not wait for the ledger of its funding.
        private static readonly ConcurrentQueue<Task<TestAccount>> Accounts = new();
        private static readonly ConcurrentQueue<Task<TestAccount>> Issuers = new();

        // The secrets of the accounts that the scene of the running attempt was made with, in the order they were made.
        private static readonly AsyncLocal<List<string>?> Recorded = new();

        private readonly List<Party> _parties = new();
        private readonly Dictionary<string, string> _secrets = new();

        /// <summary>
        /// The secrets of an attempt that the output names, to build its scene again on a fresh stand: the accounts are
        /// taken from here, in their order, and funded.
        /// </summary>
        internal static Queue<string> Replay { get; } = new();

        /// <summary>Starts the record of the accounts of one attempt, which the returned list fills with.</summary>
        internal static List<string> Record() => Recorded.Value = new List<string>();

        /// <summary>The seed of an account of this world, for what only the node can sign.</summary>
        internal string Secret(Party party) => _secrets[party.Address];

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
        /// New funded accounts on one side of another: their ids are above its id, so that it is the low account of their
        /// lines, or below it.
        /// </summary>
        internal Task<Party[]> AccountsAsync(int count, Party other, bool above) => AccountsAsync(count, above, other);

        /// <summary>The same on one side of each of several accounts.</summary>
        internal async Task<Party[]> AccountsAsync(int count, bool above, params Party[] others)
        {
            List<TestAccount> chosen = new();
            while (chosen.Count < count)
            {
                TestAccount account = Replayed() ?? await XahauStand.NewAccountAsync();
                if (others.All(other => XrplCodec.DecodeAccountID(account.Address).AsSpan()
                    .SequenceCompareTo(XrplCodec.DecodeAccountID(other.Address)) > 0 == above))
                {
                    chosen.Add(account);
                }
            }
            return Keep(await Task.WhenAll(chosen.Select(account => XahauStand.FundAsync(Balance, account))));
        }

        /// <summary>A new account funded with these drops, for a case about what it holds of XAH.</summary>
        internal async Task<Party> AccountWithAsync(ulong drops)
            => Keep([Replayed() is { } account
                ? await XahauStand.FundAsync(drops, account)
                : await XahauStand.FundAsync(drops)])[0];

        /// <summary>
        /// Many new accounts funded with these drops each, all at once: for a book of many owners, where accounts made
        /// ahead, as <see cref="AccountsAsync(int)"/> does, would be made twice over.
        /// </summary>
        internal async Task<Party[]> CrowdAsync(int count, ulong drops)
        {
            // A bound on the connections that are open at one time, not on what goes into a ledger.
            using SemaphoreSlim gate = new(32);
            return Keep(await Task.WhenAll(Enumerable.Range(0, count).Select(async _ =>
            {
                await gate.WaitAsync();
                try
                {
                    return Replayed() is { } account
                        ? await XahauStand.FundAsync(drops, account)
                        : await XahauStand.FundAsync(drops);
                }
                finally
                {
                    gate.Release();
                }
            })));
        }

        /// <summary>A new account that the ledger does not have.</summary>
        internal async Task<Party> UnfundedAsync()
            => Keep([Replayed() ?? await XahauStand.NewAccountAsync()])[0];

        /// <summary>
        /// A line of each holder for each currency of the issuer, with the value on it; the lines of all of them are made in
        /// one ledger and filled in another.
        /// </summary>
        internal async Task HoldAsync(Party issuer, string value, Party[] holders, params string[] currencies)
        {
            await DoAsync(holders
                .SelectMany(holder => currencies.Select(currency => (holder, Trust(holder, currency, issuer))))
                .ToArray());
            await DoAsync(holders
                .SelectMany(holder => currencies.Select(
                    currency => (issuer, (XahauTransaction)Pay(issuer, holder, Token(currency, issuer, value)))))
                .ToArray());
        }

        /// <summary>The <c>Sequence</c> that the next transaction of an account gets, and with it the id of its offer.</summary>
        internal async Task<uint> SequenceAsync(Party party)
        {
            JsonObject info = await XahauStand.CallAsync(
                "account_info", new JsonObject { ["account"] = party.Address, ["ledger_index"] = "current" });
            return info["account_data"]!["Sequence"]!.GetValue<uint>();
        }

        /// <summary>The reserve of an account of the stand that owns this many objects, in drops.</summary>
        internal static long Reserve(uint ownerCount) => 1_000_000 + 200_000 * (long)ownerCount;

        /// <summary>The number of objects that an account owns.</summary>
        internal async Task<uint> OwnerCountAsync(Party party)
            => (await XahauStand.AccountAsync(party.Address))["OwnerCount"]!.GetValue<uint>();

        /// <summary>
        /// Leaves an account with exactly this many drops, by a payment of the rest to another one. The fee of the payment
        /// is counted in.
        /// </summary>
        internal async Task LeaveAsync(Party party, long drops, Party to)
        {
            JsonNode root = await XahauStand.AccountAsync(party.Address);
            long balance = long.Parse(root["Balance"]!.GetValue<string>());
            await DoAsync((party, Pay(party, to, Drops(balance - drops - QuoteStand.FeeDrops))));
            Assert.AreEqual(
                drops.ToString(), (await XahauStand.AccountAsync(party.Address))["Balance"]!.GetValue<string>());
        }

        /// <summary>The id of an offer of an account.</summary>
        internal static string Id(Party owner, uint sequence) => LedgerIds.Offer(owner.Address, sequence);

        /// <summary>
        /// Sends one transaction and gives its result once it is in a validated ledger, whatever it is.
        /// </summary>
        internal async Task<string> ResultAsync(Party sender, XahauTransaction transaction)
        {
            XahauTransaction filled = transaction with
            {
                Fee = XahauAmount.Native(QuoteStand.FeeDrops),
                Sequence = await SequenceAsync(sender),
                NetworkId = QuoteStand.NetworkId,
            };
            XahauSignature signed = new XahauWallet(sender.Key, client.Network, filled.Account).Sign(filled);
            await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = signed.Blob });
            return (await ValidatedAsync(signed.Hash, filled)).Meta!.TransactionResult!;
        }

        private async Task<XahauTransactionResponse> ValidatedAsync(string hash, XahauTransaction transaction)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + RpcStand.Limit;
            XahauTransactionResponse? found;
            while ((found = await QuoteStand.TransactionAsync(client, hash)) is null)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"{transaction} was not validated.");
                await Task.Delay(TimeSpan.FromMilliseconds(200));
            }
            return found;
        }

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

            foreach ((string hash, XahauTransaction transaction) in sent)
            {
                XahauTransactionResponse found = await ValidatedAsync(hash, transaction);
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

        private static Task<TestAccount> FundAsync() => XahauStand.FundAsync(Balance);

        private static async Task<TestAccount> IssuerAccountAsync()
        {
            TestAccount account = await FundAsync();
            await RippleAsync(account);
            return account;
        }

        private static Task RippleAsync(TestAccount account)
            => RpcStand.SubmitAsync(account, "AccountSet", new JsonObject
            {
                ["SetFlag"] = (uint)AccountSetAsfFlag.asfDefaultRipple,
            });

        private static TestAccount? Replayed()
        {
            if (!Replay.TryDequeue(out string? secret))
                return null;
            using LedgerKey key = LedgerKey.FromSeed(secret);
            return new TestAccount(key.DerivedAddress, secret);
        }

        // Takes what was made ahead, or makes it now, and then makes as many again for the next time. One that failed in
        // the background is no test's to fail for.
        private async Task<Party[]> TakeAsync(
            ConcurrentQueue<Task<TestAccount>> ahead, int count, Func<Task<TestAccount>> make)
        {
            List<Task<TestAccount>> taken = new();
            while (taken.Count < count)
            {
                if (Replayed() is { } account)
                    taken.Add(ReplayedAsync(account, ripples: ReferenceEquals(ahead, Issuers)));
                else if (!ahead.TryDequeue(out Task<TestAccount>? ready))
                    taken.Add(make());
                else if (!ready.IsFaulted)
                    taken.Add(ready);
            }
            for (int i = 0; i < count; i++)
                ahead.Enqueue(make());

            return Keep(await Task.WhenAll(taken));
        }

        private static async Task<TestAccount> ReplayedAsync(TestAccount account, bool ripples)
        {
            await XahauStand.FundAsync(Balance, account);
            if (ripples)
                await RippleAsync(account);
            return account;
        }

        private Party[] Keep(TestAccount[] accounts)
        {
            Party[] parties = accounts.Select(account => new Party(account)).ToArray();
            _parties.AddRange(parties);
            foreach (TestAccount account in accounts)
            {
                _secrets[account.Address] = account.Secret;
                Recorded.Value?.Add(account.Secret);
            }
            return parties;
        }
    }
}
