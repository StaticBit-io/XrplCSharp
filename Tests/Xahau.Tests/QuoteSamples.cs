// The programs that the API of Xahau.Quotes is checked against, so that CI compiles them. Every C# block of
// DocFx/Xahau-Quotes-Guide.md and of its translation is a part of this file: TestUReadme compares the texts.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Wallet;

using Xrpl.Client.Exceptions;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>What <see cref="QuoteSamples.OneOpenOrderAsync"/> keeps in its file.</summary>
    /// <param name="Currency">The token that is bought.</param>
    /// <param name="Issuer">Its issuer.</param>
    /// <param name="Wanted">How much of the token is still wanted.</param>
    /// <param name="Pending">The record of the order that is on its way; null when there is none.</param>
    internal sealed record OpenOrder(string Currency, string Issuer, decimal Wanted, XahauPendingTransaction? Pending);

    /// <summary>
    /// They need a node with a market: <c>TestIQuoteSamples</c> and <c>TestIQuoteOpenOrder</c> run them on the stand.
    /// </summary>
    internal static class QuoteSamples
    {
        /// <summary>
        /// Buy at one's own price with a limit for everything that it can cost. The limit is in the transaction, not in
        /// the quote. <paramref name="atMyPrice"/> gives the offer at the price of <paramref name="draft"/> that gives
        /// this much: its <c>TakerPays</c> goes down in proportion.
        /// </summary>
        internal static async Task BuyWithALimitAsync(
            XahauClient client, XahauWallet wallet, OfferCreate draft, Func<XahauAmount, OfferCreate> atMyPrice,
            XahauAmount limit, AutofillOptions options, XahauSubmitOptions submitOptions)
        {
            XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
            XahauAmount largest = market.LargestTakerGets(limit);
            if (largest < draft.TakerGets)
                draft = atMyPrice(largest);
            OfferCreate offer = await client.Autofill(draft, options);
            XahauOfferQuote quote = market.Quote(offer).RequireSuccess();
            await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);
        }

        /// <summary>Replace two offers of one's own in one ledger. Each can land without the other.</summary>
        internal static async Task ReplaceTwoOffersAsync(
            IXahauClient client, XahauWallet wallet, OfferCreate newBid, OfferCreate newAsk, uint oldBid, uint oldAsk,
            AutofillOptions options, XahauSubmitOptions submitOptions)
        {
            OfferCreate bid = await client.Autofill(newBid with { OfferSequence = oldBid }, options);
            OfferCreate ask = await client.Autofill(newAsk with { OfferSequence = oldAsk, Sequence = bid.Sequence + 1 }, options);
            IReadOnlyList<XahauQuote> plan = await client.QuoteAsync([bid, ask]);
            foreach (XahauQuote step in plan)
                step.RequireSuccess();

            List<XahauPendingTransaction> sent = [];
            List<Exception> errors = [];
            try
            {
                foreach (XahauQuote step in plan)
                    sent.Add((await client.Submit(step.Transaction, wallet, submitOptions)).Pending);
            }
            catch (Exception error)
            {
                // The steps after this one were not sent. This one was not either, unless its outcome is unknown.
                if (error is XahauOutcomeUnknownException unknown)
                    sent.Add(unknown.Pending);
                if (sent.Count < plan.Count)
                    errors.Add(error);
            }

            // What is on its way can land without the rest: find out about each before anything else is sent.
            foreach (XahauPendingTransaction pending in sent)
            {
                try
                {
                    await client.WaitForOutcome(pending);
                }
                catch (XahauSubmittedException error)
                {
                    errors.Add(error);
                }
            }
            if (errors.Count > 0)
                throw new AggregateException("Not every step landed. Look at what the account has now.", errors);
        }

        /// <summary>
        /// Deliver an exact amount for the least, whatever the path. <paramref name="order"/> has no <c>Paths</c>, and
        /// <paramref name="limit"/> is the most that may be paid.
        /// </summary>
        internal static async Task<XahauPathQuotes> DeliverForTheLeastAsync(
            IXahauClient client, XahauWallet wallet, Payment order, XahauAmount limit, AutofillOptions options,
            XahauSubmitOptions submitOptions)
        {
            Payment payment = await client.Autofill(order with { SendMax = limit }, options);
            XahauPathQuotes paths = await client.QuotePathsAsync(payment);
            if (paths.BestFullDelivery is { } best)
                await client.SubmitAndWait(best.Transaction, wallet, submitOptions);
            return paths;
        }

        /// <summary>
        /// The same choice, with the default path alone when the node does not search for paths. Null when there is no
        /// way that is known to deliver in full. <paramref name="payment"/> has its <c>Fee</c> and <c>Sequence</c>.
        /// </summary>
        internal static async Task<XahauPaymentQuote?> FindTheWayAsync(IXahauClient client, Payment payment)
        {
            try
            {
                XahauPathQuotes paths = await client.QuotePathsAsync(payment);
                // A way among these can be better than every quoted one.
                foreach (XahauUnquotedPath way in paths.Unquoted)
                    Console.WriteLine($"A way without a quote: {way.Error.Message}");
                return paths.BestFullDelivery;
            }
            catch (XahauNodeException refused)
            {
                Console.WriteLine($"No search for paths: {refused.Message}");
                XahauPaymentQuote direct = (await client.QuoteAsync(payment)).RequireSuccess();
                return direct.IsDeliveredInFull == true ? direct : null;
            }
        }

        /// <summary>
        /// The whole of a program around <see cref="ReplaceOpenOffersAsync"/>. Never run by the tests: it reaches the
        /// public test network.
        /// </summary>
        internal static async Task ReplaceMyOffersAsync(string seed, string issuer, uint oldBid, uint oldAsk)
        {
            // A full path: started elsewhere, the program would not find what it sent.
            string records = Path.Combine(AppContext.BaseDirectory, "xahau-quotes.pending");
            using LedgerKey key = LedgerKey.FromSeed(seed);
            XahauWallet wallet = new(key, XahauNetwork.Testnet);
            await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
            await client.Connect();

            // An offer says what its owner gets (TakerPays) and what it gives for that (TakerGets).
            XahauAmount tenUsd = XahauAmount.Issued("USD", issuer, "10");
            OfferCreate bid = new() { Account = wallet.Account, TakerPays = tenUsd, TakerGets = XahauAmount.Xah(4m) };
            OfferCreate ask = new() { Account = wallet.Account, TakerPays = XahauAmount.Xah(6m), TakerGets = tenUsd };

            await ReplaceOpenOffersAsync(
                client, wallet, bid, ask, oldBid, oldAsk, AutofillOptions.SignedBy(key), records);
        }

        /// <summary>
        /// <see cref="ReplaceTwoOffersAsync"/>, when nothing of an earlier run has landed and both old offers are still
        /// open. It throws otherwise, and sends nothing then; an <see cref="IOException"/> says that another process works
        /// with this folder.
        /// </summary>
        internal static async Task ReplaceOpenOffersAsync(
            IXahauClient client, XahauWallet wallet, OfferCreate newBid, OfferCreate newAsk, uint oldBid, uint oldAsk,
            AutofillOptions options, string records)
        {
            XahauSubmitOptions submitOptions = RecordsIn(records);
            using FileStream only = Alone(Path.Combine(records, "lock"));
            List<XahauTransactionOutcome> earlier = [];
            await SettleAsync(client, records, earlier.Add);
            if (earlier.Count > 0)
            {
                throw new InvalidOperationException(
                    "An earlier run was applied, so nothing is sent. Look at the offers of the account, and if they are "
                    + "still to be replaced, start again with their numbers.");
            }

            // Also for a run whose records are gone. It is no proof: an offer can be taken before the ledger closes.
            HashSet<uint> open = await OpenOffersAsync(client, wallet.Account);
            if (!open.Contains(oldBid) || !open.Contains(oldAsk))
            {
                throw new InvalidOperationException(
                    $"Offer {oldBid} or {oldAsk} is not open any more, so nothing is sent.");
            }

            await ReplaceTwoOffersAsync(client, wallet, newBid, newAsk, oldBid, oldAsk, options, submitOptions);
            // Both landed: their records have nothing left to say.
            await SettleAsync(client, records, _ => { });
        }

        /// <summary>
        /// Options that write each record into <paramref name="folder"/> before its transaction is sent.
        /// <see cref="SettleAsync"/> removes the records.
        /// </summary>
        internal static XahauSubmitOptions RecordsIn(string folder)
        {
            Directory.CreateDirectory(folder);
            return XahauSubmitOptions.RecordWith((pending, _) =>
            {
                Write(Path.Combine(folder, pending.Hash + ".json"), pending);
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// <see cref="DeliverForTheLeastAsync"/> once, however often it is started with this folder. That the payment
        /// is made is written down before its record goes. True when the payment is made, now or earlier; false when no
        /// way to pay it was found and nothing was sent.
        /// </summary>
        internal static async Task<bool> PayOnceAsync(
            IXahauClient client, XahauWallet wallet, Payment order, XahauAmount limit, AutofillOptions options,
            string records)
        {
            XahauSubmitOptions submitOptions = RecordsIn(records);
            using FileStream only = Alone(Path.Combine(records, "lock"));
            string paid = Path.Combine(records, "paid");
            void Remember(XahauTransactionOutcome outcome) => Write(paid, outcome.Transaction.Hash);

            await SettleAsync(client, records, Remember);
            if (File.Exists(paid))
                return true;
            await DeliverForTheLeastAsync(client, wallet, order, limit, options, submitOptions);
            await SettleAsync(client, records, Remember);
            return File.Exists(paid);
        }

        /// <summary>
        /// Waits for the outcome of every record in <paramref name="folder"/>, and removes those whose outcome is final.
        /// It throws while one is not: send nothing new for the same purpose then. <paramref name="applied"/> gets each
        /// transaction that is in a ledger, before its record goes: what it did is done and is not to be sent again. When
        /// it throws, the record stays.
        /// </summary>
        internal static async Task SettleAsync(
            IXahauClient client, string folder, Action<XahauTransactionOutcome> applied,
            CancellationToken cancellationToken = default)
        {
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                XahauPendingTransaction pending = Read<XahauPendingTransaction>(file);
                try
                {
                    XahauTransactionOutcome outcome = await client.WaitForOutcome(pending, cancellationToken);
                    Console.WriteLine(
                        $"Applied: {pending.Hash}, {outcome.Outcome}, in ledger {outcome.Transaction.LedgerIndex}.");
                    applied(outcome);
                }
                catch (XahauTransactionFailedException failed)
                {
                    Console.WriteLine(failed.Message);
                }
                catch (XahauTransactionExpiredException expired) when (!expired.SequenceWasUsed)
                {
                    Console.WriteLine(expired.Message);
                }
                catch (XahauOutcomeUnknownException unknown)
                {
                    // Unknown is not failed. Keep what the wait has learned, for the next one.
                    Write(file, unknown.Pending);
                    throw;
                }
                File.Delete(file);
            }
        }

        /// <summary>
        /// Buys <paramref name="wanted"/> of a token for at most <paramref name="dropsPerUnit"/> drops of XAH each, with
        /// one order on its way at most, until nothing is left that an order could pay for. <paramref name="file"/> keeps
        /// what is still wanted and the record of the order: once it is there, <paramref name="wanted"/> is read no more,
        /// so take a new file for a new purchase. It stops with an exception when the outcome of an order cannot be told,
        /// and keeps the record then. <paramref name="send"/> submits with the options that it is given, as
        /// <c>client.Submit(signed, record, stop)</c> does.
        /// </summary>
        internal static async Task OneOpenOrderAsync(
            IXahauClient client, XahauWallet wallet, XahauAmount wanted, decimal dropsPerUnit, string file,
            Func<XahauSignature, XahauSubmitOptions, CancellationToken, Task> send, AutofillOptions options,
            CancellationToken cancellationToken)
        {
            // One process for the file: two would each see no order on its way.
            using FileStream only = Alone(file + ".lock");
            OpenOrder state = File.Exists(file)
                ? Read<OpenOrder>(file)
                : new OpenOrder(wanted.Currency, wanted.Issuer!, Number(wanted), null);
            // What was bought is read from the lines of this account and token: with others it would not be counted.
            if (XahauIssue.Issued(state.Currency, state.Issuer) != XahauIssue.Issued(wanted.Currency, wanted.Issuer!)
                || (state.Pending is { Account: { } owner } && owner != wallet.Account))
            {
                throw new InvalidOperationException($"{file} is of another token or account.");
            }
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.Pending is { } pending)
                {
                    // An order is on its way: nothing is quoted or filled in until its outcome is final.
                    decimal bought = 0;
                    try
                    {
                        XahauTransactionOutcome outcome = await client.WaitForOutcome(pending, cancellationToken);
                        bought = Bought(outcome.Transaction, wallet.Account, wanted);
                    }
                    catch (XahauTransactionFailedException failed)
                    {
                        // Final: a tec result, or in no ledger for good. Nothing was bought.
                        Console.WriteLine(failed.Message);
                    }
                    catch (XahauTransactionExpiredException expired) when (!expired.SequenceWasUsed)
                    {
                        // Final: not applied, and never will be. With a used Sequence another transaction may have
                        // bought: that one is thrown on, and the record stays until a person has looked.
                        Console.WriteLine(expired.Message);
                    }
                    catch (XahauOutcomeUnknownException unknown)
                    {
                        // Unknown is not failed. Keep what the wait has learned, and ask again.
                        Console.WriteLine(unknown.Message);
                        state = state with { Pending = unknown.Pending };
                        Write(file, state);
                        cancellationToken.ThrowIfCancellationRequested();
                        // Some outcomes can never be told. Long after the last ledger there is nothing to wait for.
                        if (await ValidatedIndexAsync(client, cancellationToken) > unknown.Pending.LastLedgerSequence + 10)
                        {
                            throw new InvalidOperationException(
                                $"What became of order {unknown.Pending.Hash} cannot be told. Start again first; if it ends "
                                + $"the same way, look at the transactions of the account, then set Pending in {file} to "
                                + "null and Wanted to what is still wanted.",
                                unknown);
                        }
                        await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
                        continue;
                    }
                    // One write says both what was bought and that the order is over.
                    state = state with { Wanted = Math.Max(0, state.Wanted - bought), Pending = null };
                    Write(file, state);
                }

                long drops = (long)decimal.Floor(state.Wanted * dropsPerUnit);
                if (drops < 1)
                    return;
                // Immediate or cancel: nothing stays in the book, so the outcome says all that the order buys.
                OfferCreate draft = new()
                {
                    Account = wallet.Account,
                    TakerPays = XahauAmount.Issued(wanted.Currency, wanted.Issuer!, SixteenDigits(state.Wanted)),
                    TakerGets = XahauAmount.Native(drops),
                    TypeFlags = OfferCreateFlags.tfImmediateOrCancel,
                };
                OfferCreate offer = await client.Autofill(draft, options, cancellationToken);
                XahauOfferQuote quote = await client.QuoteAsync(offer, cancellationToken: cancellationToken);
                try
                {
                    quote.RequireSuccess();
                }
                catch (XrplException error) when (error is XahauQuoteNotExactException or XahauQuoteNotSuccessfulException)
                {
                    // Not now: no fee is spent on an order that would buy nothing, or that nobody can foretell.
                    Console.WriteLine(error.Message);
                    await NextLedgerAsync(client, quote.ForLedger, cancellationToken);
                    continue;
                }
                if (Number(quote.Received!) == 0)
                {
                    await NextLedgerAsync(client, quote.ForLedger, cancellationToken);
                    continue;
                }

                XahauSignature signed = wallet.Sign(quote.Transaction);
                XahauSubmitOptions record = XahauSubmitOptions.RecordWith((sending, _) =>
                {
                    // Stored before anything is sent.
                    OpenOrder open = state with { Pending = sending };
                    Write(file, open);
                    state = open;
                    return Task.CompletedTask;
                });
                try
                {
                    await send(signed, record, cancellationToken);
                }
                catch (XahauOutcomeUnknownException unknown)
                {
                    // It may be on its way. The record is stored, and the next turn asks what became of it.
                    Console.WriteLine(unknown.Message);
                }
            }
        }

        /// <summary>How much of a token an applied transaction added to the lines of an account.</summary>
        internal static decimal Bought(XahauTransactionResponse transaction, string account, XahauAmount token)
        {
            IReadOnlyList<AffectedNode> nodes = transaction.Meta?.AffectedNodes
                ?? throw new InvalidOperationException("The metadata cannot be read, so what was bought is not known.");
            XahauIssue asset = XahauIssue.Issued(token.Currency, token.Issuer!);
            decimal bought = 0;
            foreach (AffectedNode node in nodes.Where(node => node.LedgerEntryTypeName == "RippleState"))
            {
                LedgerEntryFields now = (node.Kind == AffectedNodeKind.Created ? node.NewFields : node.FinalFields)!;
                XahauAmount low = now.Get<XahauAmount>("LowLimit")!;
                XahauAmount high = now.Get<XahauAmount>("HighLimit")!;
                // The balance of a line is as its low account sees it.
                bool isLow = low.Issuer == account && high.Issuer == token.Issuer;
                bool isHigh = high.Issuer == account && low.Issuer == token.Issuer;
                if ((!isLow && !isHigh) || XahauIssue.Issued(low.Currency, token.Issuer!) != asset)
                    continue;

                decimal after = now.Get<XahauAmount>("Balance") is { } held ? Number(held) : 0;
                decimal before = node.Kind == AffectedNodeKind.Created ? 0
                    : node.PreviousFields?.Get<XahauAmount>("Balance") is { } was ? Number(was) : after;
                bought += isLow ? after - before : before - after;
            }
            return bought;
        }

        /// <summary>Waits until the ledger of this index, or a later one, is validated.</summary>
        private static async Task NextLedgerAsync(IXahauClient client, uint index, CancellationToken cancellationToken)
        {
            do
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            while (!(await ValidatedIndexAsync(client, cancellationToken) >= index));
        }

        private static async Task<uint?> ValidatedIndexAsync(IXahauClient client, CancellationToken cancellationToken)
        {
            XahauResponse<LedgerResponse> last = await client.Request<LedgerResponse>(
                new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, cancellationToken);
            return last.Result.LedgerIndex;
        }

        /// <summary>The numbers of the open offers of an account, in all pages.</summary>
        private static async Task<HashSet<uint>> OpenOffersAsync(IXahauClient client, string account)
        {
            HashSet<uint> open = [];
            AccountOffersRequest request = new() { Account = account };
            await foreach (XahauResponse<AccountOffersResponse> page in client.RequestPages(request))
            {
                foreach (AccountOffer offer in page.Result.Offers ?? [])
                {
                    if (offer.Sequence is uint sequence)
                        open.Add(sequence);
                }
            }
            return open;
        }

        /// <summary>The value of a token amount; what a decimal cannot hold is refused rather than rounded.</summary>
        private static decimal Number(XahauAmount amount)
            => amount.TryGetDecimal(out decimal value)
                ? value
                : throw new InvalidOperationException($"{amount} does not fit into a decimal.");

        /// <summary>A number cut to the 16 significant digits of a token amount, never rounded up.</summary>
        private static string SixteenDigits(decimal value)
        {
            decimal unit = 1m;
            while (value / unit >= 10_000_000_000_000_000m)
                unit *= 10;
            while (unit > 0.0000000000000000000000000001m && value / unit < 1_000_000_000_000_000m)
                unit /= 10;
            return (decimal.Floor(value / unit) * unit).ToString("0.############################", CultureInfo.InvariantCulture);
        }

        // Held until disposed: another process that asks for it gets an IOException.
        private static FileStream Alone(string file)
            => new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        private static T Read<T>(string file)
            => JsonSerializer.Deserialize<T>(File.ReadAllText(file))
                ?? throw new InvalidOperationException($"{file} holds nothing. Find out what was sent before you remove it.");

        // Written beside and moved over: the file holds the old content or the new one, never a part of it.
        private static void Write<T>(string file, T content)
        {
            using (FileStream next = new(file + ".new", FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(next, content);
                next.Flush(flushToDisk: true);
            }
            File.Move(file + ".new", file, overwrite: true);
            // The move too, as far as the file system takes it along with the file.
            using FileStream moved = new(file, FileMode.Open, FileAccess.Write);
            moved.Flush(flushToDisk: true);
        }
    }
}
