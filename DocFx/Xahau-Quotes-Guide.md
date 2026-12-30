# Quoting Offers and Payments on Xahau

A quote says what an offer or a payment will do, before it is sent: what is paid and received, which offers are taken, what is placed in the book, and which balances are left. The `Xahau` library computes it on your side, from one validated ledger, with the arithmetic and the rules of that ledger. It does not ask the node what would happen. A quote is as good as the node it reads from: an offer or an object that the node leaves out, and leaves out consistently, cannot be seen.

Everything here is in the namespace `Xahau.Quotes`.

| Type | What it is |
|------|------------|
| [`XahauMarket`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauMarket.html) | Accounts, lines and offers at one validated ledger. It does not change and does not follow the network |
| [`XahauOfferQuote`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauOfferQuote.html), [`XahauPaymentQuote`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauPaymentQuote.html) | What one transaction would do |
| [`XahauQuoting`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauQuoting.html) | `QuoteAsync` loads and quotes in one call, `QuotePathsAsync` adds the paths that the node finds |

## Table of Contents

- [What a quote is not](#what-a-quote-is-not)
- [Three programs](#three-programs)
- [What holds in the transaction itself](#what-holds-in-the-transaction-itself)
- [One open order](#one-open-order)
- [Reservations](#reservations)
- [Plans of several transactions](#plans-of-several-transactions)
- [The order inside a ledger](#the-order-inside-a-ledger)
- [A new ledger, a new market](#a-new-ledger-a-new-market)
- [Partial success](#partial-success)
- [Paths](#paths)
- [Amendments](#amendments)
- [Grants of hooks](#grants-of-hooks)
- [How many requests a quote costs](#how-many-requests-a-quote-costs)
- [Exceptions](#exceptions)

## What a quote is not

**A quote is not a promise, and it protects nothing.**

- It is about the ledger after the loaded one, `ForLedger`. Another transaction can come before yours and take the offers that the quote counted on.
- A transaction stays valid until its `LastLedgerSequence`, which `Autofill` puts 20 ledgers ahead. It can be applied to other books than the quoted ones.
- Hooks are not run. A quote says where a hook can matter (see [Reservations](#reservations)), not what the hook does.
- It does not judge whether the `Fee` is high enough for a node to take the transaction, nor who signs it.

What protects the sender are the limits in the transaction. The network holds to them, whatever the quote said.

A quote that lacks something says so instead of guessing. `Reservations` is empty when the library knows of no reason why the ledger may differ. `RequireExact()` returns the quote or throws, and `RequireSuccess()` also asks for `tesSUCCESS`. **Call `RequireSuccess()` before you send.**

## Three programs

The programs below need these names:

```text
using Xahau.Client;               // XahauClient, XahauSubmitOptions, AutofillOptions
using Xahau.Models.Common;        // XahauAmount
using Xahau.Models.Transactions;  // OfferCreate, Payment
using Xahau.Quotes;               // XahauMarket, quotes, QuoteAsync, QuotePathsAsync
using Xahau.Wallet;               // XahauWallet
using Xrpl.Core;                  // LedgerKey
```

The [README](https://github.com/StaticBit-io/XrplCSharp#xahau) shows how to connect and to make a wallet. A client is made for one network and refuses a node of another one. `Autofill` fills in `NetworkID`, `Sequence`, `LastLedgerSequence` and `Fee`, each only when it is missing: what you set stays.

Each program takes `XahauSubmitOptions`. For money, give options that store a record before anything is sent, see [Records of what was sent](#records-of-what-was-sent). To **settle** a record is to find out what became of its transaction.

### Buy with a limit for everything it can cost

`draft` is your offer without `Fee` and `Sequence`: `TakerPays` is what you want to get, `TakerGets` what you give for it. `atMyPrice(gets)` returns the offer at the same price that gives this much, so `TakerPays` goes down in proportion.

```csharp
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
```

A market reads 50 offers of a book by default. When that is not enough for a transaction the quote has `NotEnoughLoaded` and `RequireSuccess` throws; `client.QuoteAsync(offer)` reads deeper by itself.

### Replace two offers in one ledger

`OfferSequence` cancels an old offer in the same transaction that places the new one. It is the `Sequence` of the transaction that placed the old offer, which `account_offers` shows as `seq`. The two transactions get consecutive numbers, both are quoted as a plan (`QuoteAsync` returns an `IReadOnlyList<XahauQuote>`), and both are sent before anything is waited for.

**Know what `OfferSequence` does before you rely on it.**

- The old offer is there: what is left of it is cancelled. The quote lists it in `Offers` with `XahauOfferChange.Cancelled`.
- The old offer is gone, taken whole, expired or cancelled: **nothing is cancelled, that is no error, and the new offer is placed all the same, in its full size.** The quote has no `Cancelled` entry then.
- The old offer was partly taken: the rest is cancelled, and the new offer is as large as you wrote it. It is not reduced by what was taken. To keep the total, read what is left (`account_offers`) and size the new offer by it. More can be taken before the ledger closes, and a transaction cannot be made to depend on that.
- `OfferSequence` has to be below the next `Sequence` of the account, or the transaction is refused with `temBAD_SEQUENCE`.

```csharp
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
```

Each offer can land without the other: see [Plans of several transactions](#plans-of-several-transactions). **Both in one ledger is likely, not certain.** They are sent together with consecutive numbers, but a busy node can queue one or ask for a higher fee, and `Autofill` leaves 20 ledgers for it. To allow the quoted ledger only, load the market yourself, set `LastLedgerSequence = market.ForLedger` on both before you quote on it. Each of the two can still miss that ledger on its own.

The whole program around it connects and builds the two offers:

```csharp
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
```

Before it sends anything it settles what an earlier run sent, and stops when something of it was applied. It stops also when an old offer is not open any more:

```csharp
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
```

```csharp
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
```

**The check of the open offers is no proof.** An offer can be taken between the check and the ledger, and the new one is placed all the same.

### Deliver an exact amount for the least

`order` is the payment without `Paths`; `limit` is the most that may be paid, in the token and issuer to pay with.

```csharp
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
```

Look at `paths.Unquoted` too, and know when `BestFullDelivery` is `null`: see [Paths](#paths).

### What the sending calls tell you

| Call | Returns | Nothing was sent | It may still land |
|------|---------|------------------|-------------------|
| `Submit` | At once, without waiting for a ledger: the preliminary answer of one node, with any code (`tes`, `tec`, `tem`, `tef`, `ter`, `tel`). It is no outcome: also a refused transaction can still be applied | Any exception that is not a `XahauSubmittedException` | `XahauOutcomeUnknownException`, and every returned result |
| `SubmitAndWait` | The outcome, once the transaction is in a validated ledger | Any exception that is not a `XahauSubmittedException` | `XahauOutcomeUnknownException` |
| `WaitForOutcome` | The same | It sends nothing. An `ArgumentException` says that the record cannot be used, and nothing about the transaction | `XahauOutcomeUnknownException` |

The other two kinds of `XahauSubmittedException` are final. `XahauTransactionFailedException`: it failed, in a ledger with a `tec` and the fee taken, or refused for good. `XahauTransactionExpiredException`: it was not applied and never will be; look at `SequenceWasUsed`. All of these derive from `XrplException`.

- `XahauDuplicateTransactionException`: this call sent nothing, but another call of the same client may be sending the very same transaction.
- **A step of `RecordWith` that throws stops the send.** Nothing is sent, and the caller gets its exception.
- `WaitForOutcome` waits until the transaction is validated, or until its last ledger has passed and the ledgers show that they do not have it. It gives up as unknown when the node cannot show that, for example because it lacks one of the ledgers. It also gives up as unknown when the node validates nothing for about a minute, after ten failed reads in a row, or after five minutes of a busy node. A request waits for a reconnect, so there is no fixed limit: pass a `CancellationToken`. Cancelling gives `XahauOutcomeUnknownException`, and the record stays.

### Records of what was sent

A program can die between sending a transaction and learning its outcome. It can find out later only with a record that it stored **before** the transaction was sent. `XahauSubmitOptions.RecordWith` is the step that stores it. The options below write one file for each transaction:

```csharp
internal static XahauSubmitOptions RecordsIn(string folder)
{
    Directory.CreateDirectory(folder);
    return XahauSubmitOptions.RecordWith((pending, _) =>
    {
        Write(Path.Combine(folder, pending.Hash + ".json"), pending);
        return Task.CompletedTask;
    });
}
```

The programs do not remove their records, also after a success: `SettleAsync` does. It gives you every transaction that succeeded, before its record goes. **Applied means done: do not send it again.** A record goes only when its outcome is final:

```csharp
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
```

For a payment there is one thing more: once the record of an applied payment is gone, the folder says nothing, and the next run would pay again. So write down that it is made while the record is still there. Use one folder for one purpose, here for this one payment:

```csharp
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
```

It returns `false` when no way to pay was found and nothing was sent: do not take that for a payment. When you clear up one of its records by hand and the payment turns out to be made, first create the file `paid` in the folder, then remove the record; otherwise the next start pays again.

Give a folder to one account and one process, by a full path: a program started elsewhere finds nothing in a relative one. The records are on this machine, and another one does not see them. `OneOpenOrderAsync`, `ReplaceOpenOffersAsync` and `PayOnceAsync` hold a lock file while they work: a second start with the same file or folder gets an `IOException`.

An unknown outcome is not a failure: the transaction can be in a ledger already, or get into one. An expired transaction whose `SequenceWasUsed` is `true` stays on disk too, because another transaction took its number and may have done the same thing already. Look for the transaction with that number (`expired.Pending.Sequence`) among those of the account (`AccountTransactionsRequest`, `account_tx`), and at its offers and balances. Remove the file when you know what happened. Of two numbers in a row, the second expires with its number unused when the first was never applied.

`RecordsIn`, `SettleAsync` and the programs around them use these helpers. A file is written beside the old one and moved over it, so that it is never half written. The record survives the end of the process. Whether it survives a loss of power depends on the file system: the content is flushed to the disk, the move over the old file is not guaranteed by every one.

```csharp
private static FileStream Alone(string file)
    => new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
```

```csharp
private static T Read<T>(string file)
    => JsonSerializer.Deserialize<T>(File.ReadAllText(file))
        ?? throw new InvalidOperationException($"{file} holds nothing. Find out what was sent before you remove it.");
```

```csharp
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
```

## What holds in the transaction itself

The network holds to these. A quote does not replace them.

| You want | In the transaction |
|----------|--------------------|
| A payment that delivers all or nothing, for at most this much | `Amount` without `tfPartialPayment`, and `SendMax` |
| A price limit for an offer | `TakerPays` and `TakerGets`: the offer does not trade at a worse price than theirs |
| All of an offer or nothing | `tfFillOrKill` |
| Nothing left in the book | `tfImmediateOrCancel` |
| A limit for everything that an offer can cost | `TakerGets` of at most `market.LargestTakerGets(total)`, with `TakerPays` in proportion |
| Only the quoted ledger | `LastLedgerSequence = market.ForLedger`; a transaction that misses it expires without a fee |

**`TakerGets` alone is no limit for the cost.** The transfer fee of the issuer comes on top. `LargestTakerGets(total)` gives the largest `TakerGets` that keeps the sender within `total`, however often the offer is taken in part, **at the transfer rate of the loaded ledger**. For a token it stays a margin of one part in 10^12 below `total` divided by the rate, also without a fee. A later change of the rate is not covered. Changing `TakerGets` alone changes the price, so change `TakerPays` with it. Where `fixUniversalNumber` is enabled the ledger rounds the balance at each debit, so many partial takes from a balance much larger than `total` can cost a unit of its sixteenth digit for each on top.

**`ForecastTotal` holds nothing.** It is `Spent` plus what the placed rest would cost if it were taken whole at today's transfer rate. Against another counterparty the same offer costs another fee, and an issuer can change its rate.

`Spent` is what leaves the balance of the sender, transfer fees included and the `Fee` apart. When the transaction takes an offer of the sender's own, `Spent` and `Received` are what the transaction as a whole paid and got, as if that offer were somebody else's.

## One open order

A program that quotes again in each new ledger must not send a second order while the first is on its way. The new quote cannot know about the first one: it is not in any ledger yet.

**Rule: as long as the outcome of an order is not final, do not send the next one, whatever a new quote says.** An order that is not in the next ledger can still be applied in a later one.

The sample buys a token until it has what you wanted. Its file holds what is still wanted and the record of the order that is on its way:

```csharp
internal sealed record OpenOrder(string Currency, string Issuer, decimal Wanted, XahauPendingTransaction? Pending);
```

```csharp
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
```

It needs these helpers, besides `Read` and `Write` above:

```csharp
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
```

```csharp
private static async Task NextLedgerAsync(IXahauClient client, uint index, CancellationToken cancellationToken)
{
    do
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    while (!(await ValidatedIndexAsync(client, cancellationToken) >= index));
}
```

```csharp
private static async Task<uint?> ValidatedIndexAsync(IXahauClient client, CancellationToken cancellationToken)
{
    XahauResponse<LedgerResponse> last = await client.Request<LedgerResponse>(
        new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, cancellationToken);
    return last.Result.LedgerIndex;
}
```

```csharp
private static decimal Number(XahauAmount amount)
    => amount.TryGetDecimal(out decimal value)
        ? value
        : throw new InvalidOperationException($"{amount} does not fit into a decimal.");
```

```csharp
private static string SixteenDigits(decimal value)
{
    decimal unit = 1m;
    while (value / unit >= 10_000_000_000_000_000m)
        unit *= 10;
    while (unit > 0.0000000000000000000000000001m && value / unit < 1_000_000_000_000_000m)
        unit /= 10;
    return (decimal.Floor(value / unit) * unit).ToString("0.############################", CultureInfo.InvariantCulture);
}
```

Call it with a function that submits with the options it is given:

```text
await OneOpenOrderAsync(
    client, wallet, XahauAmount.Issued("USD", issuer, "100"), 500_000m, "buy-usd.json",
    (signed, record, stop) => client.Submit(signed, record, stop),
    AutofillOptions.SignedBy(key), cancellationToken);
```

What it does in each case:

| The order | The record | Next |
|-----------|------------|------|
| Applied | Removed; what was bought is taken off what is wanted, in the same write | Quote again |
| Failed for good | Removed; nothing was bought | Quote again |
| Expired, its `Sequence` unused | Removed | Quote again |
| Expired, its `Sequence` used | Stays; the sample throws | Look at the account first |
| Outcome unknown | Stays, with what the wait has learned | Ask again, send nothing. Ten ledgers after its last one, the sample throws |
| Recorded, then the program stopped | Stays | The next run asks first. An order that was never sent expires after its last ledger. After a long stop the node may not have the ledgers any more, and then the outcome stays unknown |
| A read failed: a busy node, a lost connection | Stays as it is | The sample ends with the exception; start it again with the same file |

When the sample stops at a record, start it again first: a node that was busy or out of reach can answer now. If it ends the same way, look at the transactions and balances of the account. Then set `Pending` in the file to `null` and `Wanted` to what is still wanted.

- The order has `tfImmediateOrCancel`, so nothing of it stays in the book and its outcome says all that it buys. An order that rests in the book can be taken later: a program that places such offers has to watch them too.
- It sends nothing while the quote says that nothing would be bought, so that no fee is spent.
- A file is for one purchase. Once it is there, the amount of `wanted` is not read; another token, or a stored order of another account, is refused.
- Use an account for one such loop. A transaction of another program takes the `Sequence` of the order, which then stops at "Expired, its `Sequence` used" or at "Outcome unknown".
- An account whose hook listens to offers has `HookCanRefuse` on every quote: the sample prints it and never buys. Accept it in the sample with `XahauAccepted`, if you know the hook: see [Reservations](#reservations).
- A `decimal` holds the amounts of the sample. For an amount that does not fit it throws.

## Reservations

`quote.Reservations` lists why the ledger may differ from the quote. Each has a `Kind`, the accounts it is about, and a `Detail` for a log.

| Kind | When | Can it be accepted |
|------|------|--------------------|
| `HookCanRefuse` | A hook of the sender, or of the destination of a payment, listens to this transaction | Yes, `XahauAccepted.RefusalBy(account)` |
| `HookCanChangeReserve` | Such a hook, and a decision or an amount rests on the XAH or the owner count of its account | Yes, `XahauAccepted.ReserveChangeBy(account)` |
| `StateNotExact` | The quote follows one that a hook can refuse or change, or rests on an account that a hook may have changed | No |
| `NotEnoughLoaded` | Something that was asked for is neither loaded nor known to be absent. `EngineResult` is `null` and there are no amounts | No |

A future version can add kinds. Do not ignore one that you do not know.

You accept a reservation for one named account:

```text
quote.RequireSuccess(XahauAccepted.RefusalBy(destination));
```

What you take on yourself:

- **`RefusalBy`**: the hook can refuse with `tecHOOK_REJECTED`. The fee is taken and the `Sequence` is used. Nothing else happens.
- **`ReserveChangeBy`**: the hook can change how much XAH its account can spend before the transaction runs. The result and the amounts can differ from the quote, within the limits of the transaction: it can be filled in part, not place its rest, or fail with a `tec`. This reservation comes together with `HookCanRefuse`, so both have to be accepted.

**`StateNotExact` cannot be accepted.** An account whose hook listens has `HookCanRefuse` on every quote, and every quote after it in a plan has `StateNotExact`. **Such an account sends one transaction for each ledger.**

`UncertainAccounts` is information and no reservation: accounts whose XAH and owner count can end differently because of hooks, for example the issuer of a crossed token whose hook collects. `AcceptedAmendments` lists the amendments that you accepted by id.

`LoadedPart` is what the loaded part gives when `NotEnoughLoaded` stands. Show it to a person if you like; never act on it.

## Plans of several transactions

`QuoteAsync` with a list quotes transactions for **one** ledger, each on the state after the one before. `quote.After` is that state; you can also quote on it yourself. `RestsOn` names the transactions that a step rests on.

- Call `RequireSuccess` on **each** step. A plan goes on after a failure, and the list ends at the first quote without a result.
- **A plan is not atomic.** Each step can land alone, also when every quote succeeded. The first can land without the second. The second can land after a first that ended in a `tec`, which uses its number too.
- `Autofill` does not reserve numbers: give the second `Sequence = first.Sequence + 1`.
- **Send with `Submit` for each step, then `WaitForOutcome` for each.** `SubmitAndWait` waits for a ledger, so the second transaction would miss the ledger that the plan is about.
- A plan loads for all its steps. A transaction that may be too large for one ledger has no quote: `QuoteAsync` throws `XahauQuoteUnsupportedException` for the whole plan and gives none of the steps before it. A refusal that depends on how much was loaded, as for an offer that finds no reserve for its rest among very many offers, can happen in a plan and not to the same transaction alone.

**When a step in the middle was not sent**, the steps before it are still on their way. `ReplaceTwoOffersAsync` sends no further step after a `Submit` that threw, waits for what was sent and then throws. A refusal that `Submit` only returns does not stop it: the wait tells what became of that step. Do not call it again with the same arguments: the offers that landed are new offers now.

1. Settle the records.
2. Read what the account has: its offers and balances.
3. Load again and quote only what is still missing.

While the outcome of a transaction is open, its signed bytes (`Pending.Blob`) can be submitted again, with `XahauSubmitOptions.WithoutRecord`: keep the first record, which the options of `RecordsIn` would write over. After it expired, only a new transaction can work; when its number was not used, give it the same `Sequence`. A step after a gap in the numbers waits for the missing one and expires if nothing fills it.

## The order inside a ledger

The node decides the order of the transactions of a ledger. You cannot choose it.

- Transactions of **one account** are applied by `Sequence`, then those with tickets by ticket number. Give tickets in the order of the plan.
- The order between **different accounts** depends on a hash and cannot be predicted. A plan of several senders lands in the planned order only now and then.
- A transaction with a `tec` result is mostly not final at once: the node tries it again after the other transactions of the ledger. `tecKILLED`, `tecEXPIRED` and `tecOVERSIZE` are taken at once. With one sender and `Sequence` numbers the order stays. With tickets, or several senders, a later step can come first, and then the earlier one meets another state.
- `tecKILLED` and `tecOVERSIZE` remove offers that were found unfunded or expired. Any other `tec` takes the fee and uses the number, and changes nothing else.

So a plan with tickets cannot rely on its order after a `tec`.

**After any `tec` the offer that `OfferSequence` or `OfferID` names is still there.** It was not cancelled. A program that replaces its offers has to check the result of each step.

## A new ledger, a new market

A market is one ledger. `ForLedger`, the rules and the time stay those of the next ledger, also on `After`. **Load again for each new ledger.** A program that loads once and quotes in a loop gets quotes about a ledger that has closed.

`NextSequence` and `BalanceOf` answer about the market, not about the network: they do not know of transactions that are on their way. `BalanceOf` is what the account holds, not what it can spend.

## Partial success

`tesSUCCESS` does not mean that all of it happened, and `RequireSuccess` passes then too.

| Transaction | Look at | `false` means |
|-------------|---------|---------------|
| Payment with `tfPartialPayment` | `IsDeliveredInFull` | Less than `Amount` arrives. `Received` is what arrives |
| Offer | `IsFilled` | It did not exchange all it was for: the rest is in the book (`Placed`) or was dropped, for example because the funds ran out, the tick size rounded it to zero, or there was no reserve to place it |

So a successful offer can place nothing, or take all it wants at once. `Placed` says whether anything rests in the book, `Received` whether anything was taken. A program that means to rest an offer and not to trade requires `Placed` and a `Received` of zero. The quote is of one ledger: the offer can be taken later.

An offer that was only placed also passes: `Received` is zero then. After sending a partial payment, read the delivered amount from the metadata, never `Amount`.

## Paths

A quote follows the paths that the payment names, and the default path. `client.QuotePathsAsync(payment)` asks the node for paths (`ripple_path_find`) and quotes the payment with each, on one market. Only the paths of the node's answer are used: its amounts are computed otherwise than a transaction computes them.

- The payment has `Fee` and `Sequence` or `TicketSequence`, and no `Paths`.
- **A token needs a `SendMax`**, unless the sender is its issuer. Without one the sender pays with any of its tokens of the code, of whatever issuer, one for one.
- `Quotes` has the default path first, then the order of the node. It is not ranked. The quotes are alternatives: they share the same offers and the same number, so only one of them can be sent and they cannot be added up.
- **The list is not complete.** The node lists a set of paths only when the sender's funds deliver the whole amount over it together with the default path, and it searches less under load. With `tfNoRippleDirect` a proposal can rely on the default path, which the payment forbids.
- **Look at `Unquoted`**: ways that have no quote, with the reason. One of them can be better than every quoted one.

`BestFullDelivery` is the quote with the smallest `Spent` among those without a reservation that deliver `Amount` in full. Partial deliveries are never chosen. It is `null` when:

- no quote delivers in full;
- the sender or the destination has a hook that listens, since every way then has a reservation;
- a token is paid, and the full deliveries do not all pay with the token of one issuer, which a `SendMax` in the sender's own name allows: name the issuer in `SendMax` to have the ways ranked;
- a token is paid, and a way takes an offer of the sender's own.

A node that does not search paths, or is too busy, refuses the search, and `QuotePathsAsync` throws. The search also fails when no path can pay, as a token to an account that does not exist. `QuoteAsync` still quotes the default path, and gives the result code:

```csharp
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
```

## Amendments

The rules come from the same ledger as the market, and you cannot pass them in. `market.Rules.Enabled` lists them, and `market.Rules.Majorities` those that have a majority and will be enabled if they keep it: look there to see a change coming.

When a ledger has an amendment whose effect on offers and payments the library cannot compute, such as `AMM`, `LoadAsync` throws `XahauQuoteUnsupportedException` with the amendments. Update the library. For an amendment that the library does not know, or that its release does not support, you can take the responsibility yourself and name its id in `XahauMarketOptions.AcceptedAmendments`. The quote lists it in `AcceptedAmendments` and can be wrong.

**Private nodes.** A node can have amendments preset in its configuration. No ledger shows them, so the library does not see them, and its quotes can differ from such a node.

## Grants of hooks

An account can grant the hook of another account the right to write its state (`HookGrants`). Such a write changes the owner count of the granting account, and with it the XAH that it can spend. Nobody can tell from the ledger whether a hook uses a grant, and **no quote names the granting account**.

- A hook of the sender or the destination runs before the engine. The quote has `HookCanRefuse` for the account of the hook.
- A hook that collects runs after the engine. A following step of a plan that rests on the granting account can have no reservation at all.

If you rest on the XAH of an account that may have given a grant, send one transaction for each ledger.

## How many requests a quote costs

A market asks for the ledger, its amendments and its fees, and then for each object that the transactions can touch: accounts, trust lines, books, tickets, preauthorizations, hooks and their definitions. The number grows with the books that a transaction can reach and with the offers it takes from them, since the owner of each offer and its lines are read too. All requests name the same ledger. `QuotePathsAsync` adds one `ripple_path_find`, and filling in and sending a transaction have their own requests. Measured on past offers and payments of mainnet, one transaction to a quote. The default of `BookDepth` is 50, and the large measurement was at 20: over 3,101 compared quotes the median is 26 requests, nine in ten take at most 40 and the highest took 311 (four more, which ended without a result, took 338 to 342); for the 306 payments through a book these are 27.5, 118 and 311. The same 100 cases, chosen for their rare classes and so above the average, gave at depth 20 and 50 a median of 30 and 42 requests, nine in ten at most 60 and 93, and at the most 129 and 165.

| Option of `XahauMarketOptions` | Default | Meaning |
|--------------------------------|---------|---------|
| `BookDepth` | 50 | Offers read of each book at first, up to 400 |
| `MaxBookDepth` | 400 | How deep `QuoteAsync` may go when that was not enough |
| `MaxParallelRequests` | 4 | Requests at the same time, up to 16 |
| `MaxRequests` | 5000 | Requests in all. What is missing when they are used up is unknown, and the quote has `NotEnoughLoaded` |

On a public node mind its rate limits.

## Exceptions

All derive from `XrplException`.

| Exception | Thrown by | Meaning |
|-----------|-----------|---------|
| `XahauQuoteNotExactException` | `RequireExact`, `RequireSuccess` | A reservation is left that you did not accept, `NotEnoughLoaded` included |
| `XahauQuoteNotSuccessfulException` | `RequireSuccess` | The result is not `tesSUCCESS` |
| `XahauQuoteUnsupportedException` | `LoadAsync`, `Quote`, `QuoteAsync`, `QuotePathsAsync` | The library cannot say what would happen: an amendment, an `AccountTxnID`, or a transaction too large for a ledger |
| `XahauMarketLoadException` | loading | An answer was about another ledger or object, or about a ledger that is not validated, or `MaxRequests` does not reach to the amendments and fees |
| `XahauNodeException` | loading | The node refused a request |
| Any other `XrplException`, as `DisconnectedException` | loading | There was no usable answer: no connection, or no time |

A missing `Fee`, or neither `Sequence` nor `TicketSequence`, is an `ArgumentException`. A transaction that the wallet would not sign is a `XahauTransactionException`.
