using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;
using Xahau.Wallet;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// What a case is about: the transactions that are quoted and then sent in one ledger, in this order, and what their
    /// quotes have to say for the case to be the one it says it is.
    /// </summary>
    /// <param name="Plan">
    /// Each transaction with its sender, without <c>Fee</c>, <c>Sequence</c> and <c>LastLedgerSequence</c> unless the case
    /// is about one of them. A ticket is named in the transaction.
    /// </param>
    /// <param name="Expected">
    /// For each transaction of the plan what the metadata of the ledger do not say, so that nothing else proves it.
    /// </param>
    /// <param name="Touches">Asserts the rest of what the case says, about the quotes in the order of the plan.</param>
    internal sealed record QuoteScene(
        IReadOnlyList<(Party Sender, XahauTransaction Transaction)> Plan, IReadOnlyList<Expect> Expected,
        Action<IReadOnlyList<XahauQuote>> Touches)
    {
        /// <summary>
        /// Changes a transaction of the plan by the close time of the parent of the ledger that is quoted, which only an
        /// attempt knows, for a case about that edge.
        /// </summary>
        internal Func<XahauTransaction, uint, XahauTransaction>? AtParentClose { get; init; }

        /// <summary>How the market is loaded, for a scene whose books are deeper than the usual depth.</summary>
        internal XahauMarketOptions? Options { get; init; }
    }

    /// <summary>
    /// What a quote says that the ledger cannot be held against: whether it is filled or delivers in full, the forecast,
    /// the reason of each change of an offer, the reservations and the uncertain accounts. All of it is written by hand in
    /// the case, from the rules.
    /// </summary>
    internal sealed record Expect
    {
        private Expect(bool isPayment, bool? isWhole, XahauAmount? forecast, (string Offer, XahauOfferChange Change)[] offers)
        {
            IsPayment = isPayment;
            IsWhole = isWhole;
            ForecastTotal = forecast;
            Offers = offers;
        }

        internal bool IsPayment { get; }

        /// <summary><c>IsFilled</c> of an offer, <c>IsDeliveredInFull</c> of a payment.</summary>
        internal bool? IsWhole { get; }

        internal XahauAmount? ForecastTotal { get; }

        /// <summary>Every offer of the quote by its id, and why it changed.</summary>
        internal IReadOnlyList<(string Offer, XahauOfferChange Change)> Offers { get; }

        /// <summary>Each reservation as <see cref="QuoteStand.Reservation"/> writes it; none unless named.</summary>
        internal IReadOnlyList<string> Reservations { get; init; } = [];

        /// <summary>The uncertain accounts; none unless named.</summary>
        internal IReadOnlyList<string> Uncertain { get; init; } = [];

        internal static Expect Offer(
            bool? isFilled, XahauAmount? forecastTotal, params (string Offer, XahauOfferChange Change)[] offers)
            => new(false, isFilled, forecastTotal, offers);

        internal static Expect Payment(bool? isDeliveredInFull, params (string Offer, XahauOfferChange Change)[] offers)
            => new(true, isDeliveredInFull, null, offers);
    }

    /// <summary>
    /// Quotes a plan on the stand, sends it, and holds the quotes against the ledger. The scene is made by a function,
    /// which is called anew for each attempt: an attempt whose transactions did not all get into the ledger that was
    /// quoted, in their order, is thrown away, and by then it may have changed what it was about.
    /// </summary>
    /// <remarks>
    /// An attempt is thrown away only for what proves that it was too late or out of order. Any other refusal of what the
    /// quote says a ledger takes is a difference and fails at once. Each attempt that is thrown away is written to the
    /// output with the secrets of its accounts; to build a scene from them again, on a fresh stand, set
    /// <see cref="QuoteWorld.Replay"/> to them.
    /// </remarks>
    internal static class QuoteStand
    {
        private const int Attempts = 5;

        // The node orders the transactions of different accounts in a ledger by a hash that nobody can know in advance, so a
        // plan of several senders lands in the planned order only sometimes.
        private const int AttemptsForSeveralSenders = 12;

        internal const long FeeDrops = 1_000;

        internal const uint NetworkId = 21337;

        private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);

        /// <summary>Every transaction of the plan is in the ledger as its quote says.</summary>
        /// <returns>The quotes.</returns>
        internal static async Task<IReadOnlyList<XahauQuote>> AppliedAsync(
            IXahauClient client, Func<Task<QuoteScene>> scene)
        {
            Run run = await RunAsync(client, scene, refusedLast: false);
            List<string> differences = Compare(run, run.Quotes.Count);
            differences.AddRange(await AfterDifferencesAsync(client, run));
            Assert.AreEqual(0, differences.Count, Report(run, differences));
            AssertExpected(run);
            run.Scene.Touches(run.Quotes);
            return run.Quotes;
        }

        /// <summary>
        /// The last transaction of the plan is refused with the code that its quote has, and nothing of the scene changes by it.
        /// The ones before it are in the ledger as their quotes say.
        /// </summary>
        internal static async Task NotAppliedAsync(IXahauClient client, Func<Task<QuoteScene>> scene, string code)
        {
            Run run = await RunAsync(client, scene, refusedLast: true);
            XahauQuote last = run.Quotes[^1];
            Assert.AreEqual(code, last.EngineResult, "the code of the quote\n" + Report(run, []));
            Assert.AreEqual(false, last.IsApplied, Report(run, []));
            Assert.AreEqual(code, run.Submitted[^1], "the code of the node\n" + Report(run, []));
            List<string> differences = Compare(run, run.Quotes.Count - 1);
            // What the quote leaves is what was there before the refused one.
            differences.AddRange(await AfterDifferencesAsync(client, run));
            Assert.AreEqual(0, differences.Count, Report(run, differences));
            AssertExpected(run);
            run.Scene.Touches(run.Quotes);
        }

        /// <summary>
        /// The library refuses to quote a transaction that may be more than a ledger takes from one, with its books read
        /// whole, and the node is given it all the same: what the ledger then holds is for the caller to assert.
        /// </summary>
        /// <param name="client">The client.</param>
        /// <param name="sender">The sender.</param>
        /// <param name="draft">The transaction without <c>Fee</c> and <c>Sequence</c>.</param>
        /// <returns>The <c>result</c> of <c>tx</c> for it, from a validated ledger.</returns>
        internal static async Task<JsonObject> AboveBoundAsync(IXahauClient client, Party sender, XahauTransaction draft)
        {
            await NextLedgerAsync();
            XahauMarket market = await XahauMarket.LoadAsync(
                client, [draft], new XahauMarketOptions { BookDepth = 400 });
            XahauTransaction filled = draft with
            {
                Fee = XahauAmount.Native(FeeDrops),
                Sequence = market.NextSequence(draft.Account),
                NetworkId = NetworkId,
            };
            XahauQuoteUnsupportedException refused =
                Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(filled));
            Assert.AreEqual(0, refused.Amendments.Count, refused.Message);
            StringAssert.Contains(refused.Message, "918744 bytes");

            XahauSignature signed = new XahauWallet(sender.Key, client.Network, filled.Account).Sign(filled);
            JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = signed.Blob });
            DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
            while (true)
            {
                JsonObject found = await XahauStand.CallAsync("tx", new JsonObject { ["transaction"] = signed.Hash });
                if (found["validated"]?.GetValue<bool>() == true)
                    return found;
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"{filled} was not validated: {answer.ToJsonString()}");
                await Task.Delay(Poll);
            }
        }

        /// <summary>
        /// The ledger differs from the quote of the last transaction because of a hook. The members that differ are exactly
        /// those of <paramref name="members"/>, <paramref name="how"/> asserts how, and every other member is equal. The
        /// transactions before the last are in the ledger as their quotes say.
        /// </summary>
        /// <param name="client">The client.</param>
        /// <param name="scene">The scene.</param>
        /// <param name="members">The names that the lines of <see cref="QuoteComparison"/> begin with.</param>
        /// <param name="how">How the ledger differs.</param>
        /// <param name="nobodyIsNamed">
        /// The one case in which nothing announces the difference. Without it the last quote has to have a reservation of a
        /// hook, or an uncertain account.
        /// </param>
        internal static async Task HookDivergesAsync(
            IXahauClient client, Func<Task<QuoteScene>> scene, Func<XahauQuote, IReadOnlyList<string>> members,
            Action<XahauQuote, XahauTransactionResponse> how, bool nobodyIsNamed = false)
        {
            Run run = await RunAsync(client, scene, refusedLast: false);
            List<string> differences = Compare(run, run.Quotes.Count - 1);
            Assert.AreEqual(0, differences.Count, Report(run, differences));
            AssertExpected(run);

            XahauQuote last = run.Quotes[^1];
            bool isAnnounced = last.UncertainAccounts.Count > 0 || last.Reservations.Any(one =>
                one.Kind is XahauReservationKind.HookCanRefuse or XahauReservationKind.HookCanChangeReserve);
            Assert.AreEqual(!nobodyIsNamed, isAnnounced, "whether the quote warns\n" + Report(run, []));
            IReadOnlyList<string> diverged = QuoteComparison.Differences(last, run.Read[^1]);
            CollectionAssert.AreEquivalent(
                members(last).ToList(),
                diverged.Select(one => one[..one.IndexOf(':')]).ToList(),
                Report(run, diverged));
            run.Scene.Touches(run.Quotes);
            how(last, run.Read[^1]);
        }

        /// <summary>A reservation in one line: its kind and its accounts.</summary>
        internal static string Reservation(XahauReservationKind kind, params Party[] accounts)
            => Reservation(kind, accounts.Select(party => party.Address));

        private static string Reservation(XahauReservationKind kind, IEnumerable<string> accounts)
            => $"{kind} {string.Join(",", accounts.Order(StringComparer.Ordinal))}";

        private static void AssertExpected(Run run)
        {
            for (int i = 0; i < run.Quotes.Count; i++)
            {
                XahauQuote quote = run.Quotes[i];
                Expect expected = run.Scene.Expected[i];
                string name = $"[{i}] {quote.EngineResult}";
                Assert.AreEqual(expected.IsPayment, quote is XahauPaymentQuote, $"{name}: what was expected of it");
                if (quote is XahauOfferQuote offer)
                {
                    Assert.AreEqual(expected.IsWhole, offer.IsFilled, $"{name}: IsFilled");
                    Assert.AreEqual(expected.ForecastTotal, offer.ForecastTotal, $"{name}: ForecastTotal");
                }
                else
                {
                    Assert.AreEqual(
                        expected.IsWhole, ((XahauPaymentQuote)quote).IsDeliveredInFull, $"{name}: IsDeliveredInFull");
                }
                CollectionAssert.AreEquivalent(
                    expected.Offers.Select(one => $"{one.Offer} {one.Change}").ToList(),
                    quote.Offers.Select(one => $"{one.OfferId} {one.Change}").ToList(),
                    $"{name}: offers {string.Join("; ", quote.Offers.Select(one => $"{one.OfferId} {one.Change}"))}");
                CollectionAssert.AreEquivalent(
                    expected.Reservations.ToList(),
                    quote.Reservations.Select(one => Reservation(one.Kind, one.Accounts)).ToList(),
                    $"{name}: reservations {string.Join(" ", quote.Reservations.Select(one => one.Detail))}");
                CollectionAssert.AreEquivalent(
                    expected.Uncertain.ToList(), quote.UncertainAccounts.ToList(), $"{name}: uncertain accounts");
            }
        }

        // ----- one attempt -----

        // Submitted holds the code of submit for each transaction; Read the transactions that are in the ledger.
        private sealed record Run(
            QuoteScene Scene, XahauMarket Start, IReadOnlyList<XahauQuote> Quotes, IReadOnlyList<XahauSignature> Signed,
            IReadOnlyList<string> Submitted, IReadOnlyList<XahauTransactionResponse> Read, IReadOnlyList<string> Secrets);

        private static async Task<Run> RunAsync(IXahauClient client, Func<Task<QuoteScene>> factory, bool refusedLast)
        {
            List<string> lost = new();
            int most = Attempts;
            for (int attempt = 1; attempt <= most; attempt++)
            {
                List<string> secrets = QuoteWorld.Record();
                QuoteScene scene = await factory();
                Assert.AreEqual(scene.Plan.Count, scene.Expected.Count, "One Expect for each transaction of the plan.");
                string[] senders = scene.Plan.Select(step => step.Sender.Address).ToArray();
                if (senders.Distinct().Count() > 1)
                    most = AttemptsForSeveralSenders;

                // Just after a ledger closed, so that there is a whole interval for loading and sending.
                await NextLedgerAsync();
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                XahauMarket start = await XahauMarket.LoadAsync(
                    client, scene.Plan.Select(step => step.Transaction).ToList(), scene.Options);

                uint close = scene.AtParentClose is null ? 0 : await CloseTimeAsync(start.ForLedger - 1);
                XahauMarket market = start;
                List<XahauQuote> quotes = new();
                List<XahauSignature> signed = new();
                foreach ((Party sender, XahauTransaction draft) in scene.Plan)
                {
                    XahauTransaction filled = (scene.AtParentClose?.Invoke(draft, close) ?? draft) with
                    {
                        Fee = draft.Fee ?? XahauAmount.Native(FeeDrops),
                        Sequence = draft.TicketSequence is null ? market.NextSequence(draft.Account) : 0u,
                        LastLedgerSequence = market.ForLedger,
                        NetworkId = NetworkId,
                    };
                    XahauQuote quote = market.Quote(filled);
                    if (quote.EngineResult is null)
                        Assert.Fail($"No result: {string.Join(" ", quote.Reservations.Select(one => one.Detail))}");
                    // What a user sends is the transaction of the quote.
                    Assert.AreEqual(filled, quote.Transaction);
                    quotes.Add(quote);
                    signed.Add(new XahauWallet(sender.Key, client.Network, filled.Account).Sign(quote.Transaction));
                    market = quote.After;
                }
                Console.WriteLine($"DBG loaded and quoted in {watch.ElapsedMilliseconds} ms");
                foreach (XahauQuote q in quotes)
                    Console.WriteLine($"DBG {q.EngineResult} spent {(q as XahauOfferQuote)?.Spent ?? (q as XahauPaymentQuote)?.Spent} got {(q as XahauOfferQuote)?.Received} forecast {(q as XahauOfferQuote)?.ForecastTotal} filled {(q as XahauOfferQuote)?.IsFilled} placed {(q as XahauOfferQuote)?.Placed} offers {q.Offers.Count} {string.Join(";", q.Offers.Take(3).Select(o => $"{o.Change} paid {o.Paid} got {o.Received} left {o.TakerPays}/{o.TakerGets}"))}");
                AssertItCanLandInItsOrder(senders, quotes);

                List<string> submitted = new();
                foreach (XahauSignature one in signed)
                {
                    JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = one.Blob });
                    submitted.Add(answer["engine_result"]?.GetValue<string>() ?? answer.ToJsonString());
                }
                // The open ledger once all are sent: while it is the one that was quoted, all that the node took are in it.
                uint open = (await XahauStand.CallAsync("ledger_current", new JsonObject()))["ledger_current_index"]!
                    .GetValue<uint>();

                await LedgerAsync(start.ForLedger);
                int expected = refusedLast ? signed.Count - 1 : signed.Count;
                List<XahauTransactionResponse> read = new();
                // Why each one is not there, when that is a matter of time or order.
                List<string> late = new();
                HashSet<string> lateSenders = new(StringComparer.Ordinal);
                for (int i = 0; i < signed.Count; i++)
                {
                    string code = submitted[i];
                    string name = $"[{i}] submit gave {code}";
                    if (refusedLast && i == signed.Count - 1)
                    {
                        if (code != quotes[i].EngineResult && code == "tefMAX_LEDGER")
                            late.Add(name);
                        continue;
                    }

                    XahauTransactionResponse? response = await TransactionAsync(client, signed[i].Hash);
                    if (response?.LedgerIndex == start.ForLedger)
                    {
                        read.Add(response);
                        continue;
                    }

                    // The ledger had closed; the number of an earlier one of the sender was not used for that reason; or the
                    // node holds it for a later ledger, for which it is then too late.
                    bool isLate = code is "tefMAX_LEDGER" or "terQUEUED"
                        || (code == "terPRE_SEQ" && lateSenders.Contains(senders[i]))
                        // Taken into an open ledger, and the ledger that was quoted closed while the plan was sent.
                        || (IsTaken(code) && open != start.ForLedger);
                    if (!isLate)
                    {
                        Assert.Fail(Report(
                            new Run(scene, start, quotes, signed, submitted, read, secrets),
                            [$"{name}, the quote says {quotes[i].EngineResult}, and it is not in ledger {start.ForLedger} "
                                + $"(open ledger after sending: {open})"]));
                    }
                    late.Add(name);
                    lateSenders.Add(senders[i]);
                }

                string? why = late.Count > 0
                    ? $"late for ledger {start.ForLedger}: {string.Join(", ", late)}"
                    : await OrderAsync(start, read);
                if (why is null)
                {
                    if (refusedLast)
                        Assert.IsNull(await TransactionAsync(client, signed[^1].Hash), "The refused one is in a ledger.");
                    return new Run(scene, start, quotes, signed, submitted, read, secrets);
                }
                lost.Add($"attempt {attempt}: {why}; accounts {string.Join(",", secrets)}");
                Console.WriteLine(lost[^1]);
            }

            throw new AssertFailedException($"No attempt counted.\n{string.Join("\n", lost)}");
        }

        private static bool IsTaken(string code)
            => code.StartsWith("tes", StringComparison.Ordinal) || code.StartsWith("tec", StringComparison.Ordinal);

        // In the first passes of a ledger an ordinary tec is tried again and not claimed (Transactor.cpp:2402-2423,
        // BuildLedger.cpp:144-204), so what another sender has after it comes before it: such a plan never lands.
        private static void AssertItCanLandInItsOrder(string[] senders, List<XahauQuote> quotes)
        {
            for (int i = 0; i < quotes.Count; i++)
            {
                string code = quotes[i].EngineResult!;
                if (code.StartsWith("tec", StringComparison.Ordinal) && code != "tecKILLED")
                {
                    Assert.IsFalse(
                        senders.Skip(i + 1).Any(sender => sender != senders[i]),
                        $"The node applies [{i}] {code} after what another sender has behind it: give the plan one sender.");
                }
            }
        }

        // The transaction as a validated ledger has it; null when none has it.
        internal static async Task<XahauTransactionResponse?> TransactionAsync(IXahauClient client, string hash)
        {
            try
            {
                XahauTransactionResponse response =
                    (await RpcStand.CallAsync<XahauTransactionResponse>(client, new TxRequest { Transaction = hash })).Result;
                return response.Validated == true ? response : null;
            }
            catch (XahauNodeException e) when (e.Error == "txnNotFound")
            {
                return null;
            }
        }

        // Why the ledger does not count: they are out of their order, or another one before the last of them touched what
        // the scene is about.
        private static async Task<string?> OrderAsync(XahauMarket start, IReadOnlyList<XahauTransactionResponse> read)
        {
            if (read.Count == 0)
                return null;

            uint[] places = read.Select(one => one.Meta!.TransactionIndex!.Value).ToArray();
            if (!places.SequenceEqual(places.Order()))
                return $"out of order in the ledger: {string.Join(", ", places)}";

            HashSet<string> scene = new(StringComparer.OrdinalIgnoreCase);
            scene.UnionWith(start.State.Snapshot.Accounts.Select(account => LedgerIds.AccountRoot(account.Address)));
            scene.UnionWith(start.State.Snapshot.Offers.Select(offer => offer.Index));
            // Not the fee settings: a payment that makes an account counts it there, as does every other one in the ledger,
            // and no quote says anything of that count.
            scene.UnionWith(read.SelectMany(one => one.Meta!.AffectedNodes!)
                .Where(node => node.LedgerEntryTypeName != "FeeSettings")
                .Select(node => node.LedgerIndex!));

            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject
            {
                ["ledger_index"] = start.ForLedger, ["transactions"] = true, ["expand"] = true,
            });
            HashSet<string> ours = read.Select(one => one.Hash!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (JsonNode? transaction in answer["ledger"]!["transactions"]!.AsArray())
            {
                JsonNode meta = transaction!["metaData"] ?? transaction["meta"]!;
                string hash = transaction["hash"]!.GetValue<string>();
                if (ours.Contains(hash) || meta["TransactionIndex"]!.GetValue<uint>() > places[^1])
                    continue;
                bool touches = meta["AffectedNodes"]!.AsArray()
                    .Any(node => scene.Contains(node!.AsObject().Single().Value!["LedgerIndex"]!.GetValue<string>()));
                if (touches)
                    return $"transaction {hash} of the same ledger touched the scene first";
            }
            return null;
        }

        private static async Task<uint> CloseTimeAsync(uint index)
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = index });
            return answer["ledger"]!["close_time"]!.GetValue<uint>();
        }

        private static async Task<uint> ValidatedAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = "validated" });
            return uint.Parse(answer["ledger"]!["ledger_index"]!.GetValue<string>());
        }

        private static async Task NextLedgerAsync() => await LedgerAsync(await ValidatedAsync() + 1);

        private static async Task LedgerAsync(uint index)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
            while (await ValidatedAsync() < index)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"Ledger {index} was not validated within {WaitLimit}.");
                await Task.Delay(Poll);
            }
        }

        // ----- comparing -----

        private static List<string> Compare(Run run, int count)
        {
            List<string> differences = new();
            for (int i = 0; i < count; i++)
            {
                Assert.AreEqual(run.Start.ForLedger, run.Quotes[i].ForLedger);
                differences.AddRange(QuoteComparison.Differences(run.Quotes[i], run.Read[i])
                    .Select(difference => $"[{i}] {difference}"));
            }
            return differences;
        }

        private static string Report(Run run, IReadOnlyList<string> differences)
        {
            string plan = string.Join("\n", run.Quotes.Select((quote, i) =>
                $"[{i}] {quote.Transaction} -> quote {quote.EngineResult}, submit {run.Submitted.ElementAtOrDefault(i)}"));
            string ledger = string.Join("\n", run.Read.Select((one, i) => $"[{i}] {one.Hash} {one.Meta!.TransactionResult}"));
            return $"{differences.Count} differences in ledger {run.Start.ForLedger}:\n{string.Join("\n", differences)}\n"
                + $"{plan}\n{ledger}\naccounts {string.Join(",", run.Secrets)}";
        }

        // The state after the last quote against a market loaded from the ledger that was quoted. The new one is loaded for
        // the same transactions and, so that it has every account, line and offer of the state, for a payment along each
        // account and line and an offer against each offer.
        private static async Task<IReadOnlyList<string>> AfterDifferencesAsync(IXahauClient client, Run run)
        {
            MarketState after = run.Quotes[^1].After.State;
            JsonObject expected = after.ToJson();
            static string Line(JsonObject item) => $"{Text(item, "account")} {Text(item, "peer")} {Text(item, "currency")}";

            List<XahauTransaction> transactions = run.Quotes.Select(quote => quote.Transaction).ToList();
            List<string> accounts = Index(expected, "accounts", item => Text(item, "account")).Keys.ToList();
            foreach (string account in accounts)
            {
                transactions.Add(new Payment
                {
                    Account = account,
                    Destination = accounts.First(other => other != account),
                    Amount = XahauAmount.Native(1),
                });
            }
            foreach (JsonObject line in Index(expected, "lines", Line).Values)
            {
                transactions.Add(new Payment
                {
                    Account = Text(line, "account"),
                    Destination = Text(line, "peer"),
                    Amount = XahauAmount.Issued(Text(line, "currency"), Text(line, "peer"), "1"),
                });
            }
            // The type of an offer of the engine has a name that Xrpl has too, so it is not written here.
            foreach (var offer in after.Snapshot.Offers)
            {
                var pays = offer.TakerPays;
                var gets = offer.TakerGets;
                transactions.Add(new OfferCreate
                {
                    Account = offer.Account,
                    TakerPays = gets.Asset.Issuer is null
                        ? XahauAmount.Native(1)
                        : XahauAmount.Issued(gets.Asset.Currency, gets.Asset.Issuer, "1"),
                    TakerGets = pays.Asset.Issuer is null
                        ? XahauAmount.Native(1)
                        : XahauAmount.Issued(pays.Asset.Currency, pays.Asset.Issuer, "1"),
                });
            }

            XahauMarket loaded = await XahauMarket.LoadAsync(
                client, transactions,
                new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Index(run.Start.ForLedger), BookDepth = 400 });
            JsonObject actual = loaded.State.ToJson();

            List<string> differences = new();
            HashSet<string> uncertain = run.Quotes.SelectMany(quote => quote.UncertainAccounts)
                .ToHashSet(StringComparer.Ordinal);
            Dictionary<string, JsonObject> loadedAccounts = Index(actual, "accounts", item => Text(item, "account"));
            foreach ((string key, JsonObject item) in Index(expected, "accounts", item => Text(item, "account")))
            {
                if (!loadedAccounts.TryGetValue(key, out JsonObject? other))
                {
                    differences.Add($"After: account {key} is not in the loaded market");
                    continue;
                }
                if (uncertain.Contains(key))
                {
                    item.Remove("balance");
                    item.Remove("owner_count");
                }
                Members(differences, $"After: account {key}", item, other);
            }

            Dictionary<string, JsonObject> stated = Index(expected, "lines", Line);
            Dictionary<string, JsonObject> loadedLines = Index(actual, "lines", Line);
            foreach ((string key, JsonObject item) in stated)
            {
                if (!loadedLines.TryGetValue(key, out JsonObject? other))
                    differences.Add($"After: line {key} is not in the ledger");
                else
                    Members(differences, $"After: line {key}", item, other);
            }
            // Both read the lines of the same transactions, so a line of the ledger alone is one that the state has lost.
            // But for one owner: of an offer that the plan names by its id the state has the offer and not the account,
            // while the new market reads its book and with it its lines.
            HashSet<string> named = run.Quotes
                .Select(quote => (quote.Transaction as OfferCreate)?.OfferId)
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            HashSet<string> onlyNamed = after.Snapshot.Offers
                .Where(offer => named.Contains(offer.Index) && !accounts.Contains(offer.Account))
                .Select(offer => offer.Account)
                .ToHashSet(StringComparer.Ordinal);
            foreach ((string key, JsonObject item) in loadedLines.Where(one => !stated.ContainsKey(one.Key)))
            {
                if (!onlyNamed.Contains(Text(item, "account")) && !onlyNamed.Contains(Text(item, "peer")))
                    differences.Add($"After: line {key} is in the ledger only");
            }

            // In the order of the list, which the engine takes offers of one price in.
            List<JsonObject> offers = expected["offers"]!.AsArray().Select(item => item!.AsObject()).ToList();
            Dictionary<string, JsonObject> loadedOffers = Index(actual, "offers", item => Text(item, "index"));
            foreach (JsonObject item in offers)
            {
                string key = Text(item, "index");
                if (!loadedOffers.TryGetValue(key, out JsonObject? other))
                {
                    differences.Add($"After: offer {key} is not in the ledger");
                    continue;
                }
                // Whether an offer was read from its book or named by a transaction is a matter of loading.
                item.Remove("entered_later");
                Members(differences, $"After: offer {key}", item, other);
            }

            List<string> byQuality = offers.OrderBy(item => Text(item, "quality"), StringComparer.Ordinal)
                .Select(item => Text(item, "index").ToUpperInvariant())
                .ToList();
            foreach ((MarketNeed need, LoadedBook book) in loaded.State.Books)
            {
                if (!book.Part.IsWhole)
                {
                    differences.Add($"After: the book {need.Key} was not read whole");
                    continue;
                }
                List<string> ledger = book.Part.Offers.Select(offer => offer.Id.ToUpperInvariant()).ToList();
                foreach (string id in ledger.Where(id => !byQuality.Contains(id)))
                    differences.Add($"After: offer {id} is in the ledger only");
                List<string> state = byQuality.Where(ledger.Contains).ToList();
                if (!state.SequenceEqual(ledger.Where(byQuality.Contains)))
                {
                    differences.Add(
                        $"After: the order of the book {need.Key}: state {string.Join(" ", state)}, ledger {string.Join(" ", ledger)}");
                }
            }
            return differences;
        }

        private static bool IsZero(string json) => json is "null" or "\"0\"";

        private static Dictionary<string, JsonObject> Index(JsonObject state, string list, Func<JsonObject, string> key)
            => state[list]!.AsArray().Select(item => item!.AsObject()).ToDictionary(key);

        private static string Text(JsonObject item, string name) => item[name]!.GetValue<string>();

        private static void Members(List<string> differences, string name, JsonObject state, JsonObject loaded)
        {
            foreach ((string member, JsonNode? value) in state)
            {
                string one = value?.ToJsonString() ?? "null";
                string other = loaded[member]?.ToJsonString() ?? "null";
                // A limit of zero is written both ways (DexSnapshot.cs, DexTrustLine): a line that the run made has none.
                if (member is "limit" or "peer_limit" && IsZero(one) && IsZero(other))
                    continue;
                if (one != other)
                    differences.Add($"{name} {member}: state {one}, ledger {other}");
            }
        }
    }
}
