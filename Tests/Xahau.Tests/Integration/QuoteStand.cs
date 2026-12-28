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
    /// quotes have to show for the case to be the one it says it is.
    /// </summary>
    /// <param name="Plan">
    /// Each transaction with its sender, without <c>Fee</c>, <c>Sequence</c> and <c>LastLedgerSequence</c>. A ticket is
    /// named in the transaction.
    /// </param>
    /// <param name="Touches">Asserts about the quotes, in the order of the plan.</param>
    internal sealed record QuoteScene(
        IReadOnlyList<(Party Sender, XahauTransaction Transaction)> Plan, Action<IReadOnlyList<XahauQuote>> Touches);

    /// <summary>
    /// Quotes a plan on the stand, sends it, and holds the quotes against the ledger. The scene is made by a function,
    /// which is called anew for each attempt: an attempt whose transactions did not all get into the ledger that was
    /// quoted, in their order, is thrown away, and by then it may have changed what it was about.
    /// </summary>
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
            Assert.AreEqual(code, last.EngineResult, "the code of the quote");
            Assert.AreEqual(false, last.IsApplied);
            Assert.AreEqual(code, run.Submitted[^1], "the code of the node");
            List<string> differences = Compare(run, run.Quotes.Count - 1);
            // What the quote leaves is what was there before the refused one.
            differences.AddRange(await AfterDifferencesAsync(client, run));
            Assert.AreEqual(0, differences.Count, Report(run, differences));
            run.Scene.Touches(run.Quotes);
        }

        /// <summary>
        /// The ledger differs from the quote of the last transaction because of a hook, in the way that <paramref name="how"/>
        /// asserts. The ones before it are in the ledger as their quotes say.
        /// </summary>
        internal static async Task HookDivergesAsync(
            IXahauClient client, Func<Task<QuoteScene>> scene, Action<XahauQuote, XahauTransactionResponse> how)
        {
            Run run = await RunAsync(client, scene, refusedLast: false);
            List<string> differences = Compare(run, run.Quotes.Count - 1);
            Assert.AreEqual(0, differences.Count, Report(run, differences));
            Assert.AreNotEqual(
                0, QuoteComparison.Differences(run.Quotes[^1], run.Read[^1]).Count, "The ledger does not differ from the quote.");
            run.Scene.Touches(run.Quotes);
            how(run.Quotes[^1], run.Read[^1]);
        }

        /// <summary>A scene's assertions, for a case in which the library knows of no reason why the ledger may differ.</summary>
        internal static Action<IReadOnlyList<XahauQuote>> Unreserved(Action<IReadOnlyList<XahauQuote>> touches)
            => quotes =>
            {
                foreach (XahauQuote quote in quotes)
                {
                    Assert.AreEqual(
                        0, quote.Reservations.Count, string.Join("\n", quote.Reservations.Select(one => one.Detail)));
                    Assert.AreEqual(0, quote.UncertainAccounts.Count);
                }
                touches(quotes);
            };

        // ----- one attempt -----

        // Submitted holds the code of submit for each transaction; Read the transactions that are in the ledger.
        private sealed record Run(
            QuoteScene Scene, XahauMarket Start, IReadOnlyList<XahauQuote> Quotes, IReadOnlyList<XahauSignature> Signed,
            IReadOnlyList<string> Submitted, IReadOnlyList<XahauTransactionResponse> Read);

        private static async Task<Run> RunAsync(IXahauClient client, Func<Task<QuoteScene>> factory, bool refusedLast)
        {
            List<string> lost = new();
            int most = Attempts;
            for (int attempt = 1; attempt <= most; attempt++)
            {
                QuoteScene scene = await factory();
                if (scene.Plan.Select(step => step.Sender.Address).Distinct().Count() > 1)
                    most = AttemptsForSeveralSenders;

                // Just after a ledger closed, so that there is a whole interval for loading and sending.
                await NextLedgerAsync();
                XahauMarket start = await XahauMarket.LoadAsync(client, scene.Plan.Select(step => step.Transaction).ToList());

                XahauMarket market = start;
                List<XahauQuote> quotes = new();
                List<XahauSignature> signed = new();
                foreach ((Party sender, XahauTransaction draft) in scene.Plan)
                {
                    XahauTransaction filled = draft with
                    {
                        Fee = draft.Fee ?? XahauAmount.Native(FeeDrops),
                        Sequence = draft.TicketSequence is null ? market.NextSequence(draft.Account) : 0u,
                        LastLedgerSequence = market.ForLedger,
                        NetworkId = NetworkId,
                    };
                    XahauQuote quote = market.Quote(filled);
                    if (quote.EngineResult is null)
                        Assert.Fail($"No result: {string.Join(" ", quote.Reservations.Select(one => one.Detail))}");
                    quotes.Add(quote);
                    signed.Add(new XahauWallet(sender.Key, client.Network, filled.Account).Sign(filled));
                    market = quote.After;
                }

                List<string> submitted = new();
                foreach (XahauSignature one in signed)
                {
                    JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject { ["tx_blob"] = one.Blob });
                    submitted.Add(answer["engine_result"]?.GetValue<string>() ?? answer.ToJsonString());
                }

                await LedgerAsync(start.ForLedger);
                int expected = refusedLast ? signed.Count - 1 : signed.Count;
                List<XahauTransactionResponse> read = new();
                foreach (XahauSignature one in signed.Take(expected))
                {
                    if (await TransactionAsync(client, one.Hash) is { } response && response.LedgerIndex == start.ForLedger)
                        read.Add(response);
                }

                string? why = read.Count < expected
                    ? $"{read.Count} of {expected} in ledger {start.ForLedger}, submit gave {string.Join(", ", submitted)}"
                    : await OrderAsync(start, read);
                if (why is null)
                {
                    if (refusedLast)
                        Assert.IsNull(await TransactionAsync(client, signed[^1].Hash), "The refused one is in a ledger.");
                    return new Run(scene, start, quotes, signed, submitted, read);
                }
                lost.Add($"attempt {attempt}: {why}");
            }

            throw new AssertFailedException($"No attempt counted.\n{string.Join("\n", lost)}");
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
            scene.UnionWith(read.SelectMany(one => one.Meta!.AffectedNodes!).Select(node => node.LedgerIndex!));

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
                $"[{i}] {quote.Transaction} -> quote {quote.EngineResult}, submit {run.Submitted[i]}"));
            string ledger = string.Join("\n", run.Read.Select((one, i) => $"[{i}] {one.Hash} {one.Meta!.TransactionResult}"));
            return $"{differences.Count} differences in ledger {run.Start.ForLedger}:\n{string.Join("\n", differences)}\n"
                + $"{plan}\n{ledger}";
        }

        // The state after the last quote against a market loaded from the ledger that was quoted. The new one is loaded for
        // the same transactions and, so that it has every account and line of the state, for a payment along each of them.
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

            XahauMarket loaded = await XahauMarket.LoadAsync(
                client, transactions,
                new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Index(run.Start.ForLedger), BookDepth = 400 });
            JsonObject actual = loaded.State.ToJson();

            List<string> differences = new();
            Dictionary<string, JsonObject> loadedAccounts = Index(actual, "accounts", item => Text(item, "account"));
            foreach ((string key, JsonObject item) in Index(expected, "accounts", item => Text(item, "account")))
            {
                if (!loadedAccounts.TryGetValue(key, out JsonObject? other))
                    differences.Add($"After: account {key} is not in the loaded market");
                else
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
            foreach (string key in loadedLines.Keys.Where(key => !stated.ContainsKey(key)))
                differences.Add($"After: line {key} is in the ledger only");

            Dictionary<string, JsonObject> offers = Index(expected, "offers", item => Text(item, "index"));
            Dictionary<string, JsonObject> loadedOffers = Index(actual, "offers", item => Text(item, "index"));
            foreach ((string key, JsonObject item) in offers)
            {
                if (loadedOffers.TryGetValue(key, out JsonObject? other))
                {
                    item.Remove("entered_later");
                    Members(differences, $"After: offer {key}", item, other);
                }
                else
                {
                    // In a book that the new market did not read, as that of an offer the plan placed.
                    JsonObject answer = await XahauStand.CallAsync(
                        "ledger_entry", new JsonObject { ["index"] = key, ["ledger_index"] = run.Start.ForLedger });
                    if (answer["node"] is null)
                        differences.Add($"After: offer {key} is not in the ledger");
                }
            }

            // Of a book that the state has whole, every offer that the ledger has is one of the state.
            foreach ((MarketNeed need, LoadedBook book) in loaded.State.Books)
            {
                if (after.Book(need) is not { IsWhole: true })
                    continue;
                foreach (LoadedOffer offer in book.Part.Offers.Where(offer => !offers.ContainsKey(offer.Id.ToUpperInvariant())))
                    differences.Add($"After: offer {offer.Id} is in the ledger only");
            }
            return differences;
        }

        private static Dictionary<string, JsonObject> Index(JsonObject state, string list, Func<JsonObject, string> key)
            => state[list]!.AsArray().Select(item => item!.AsObject()).ToDictionary(key);

        private static string Text(JsonObject item, string name) => item[name]!.GetValue<string>();

        private static void Members(List<string> differences, string name, JsonObject state, JsonObject loaded)
        {
            foreach ((string member, JsonNode? value) in state)
            {
                string one = value?.ToJsonString() ?? "null";
                string other = loaded[member]?.ToJsonString() ?? "null";
                if (one != other)
                    differences.Add($"{name} {member}: state {one}, ledger {other}");
            }
        }
    }
}
