[![NuGet Badge](https://buildstats.info/nuget/Xrpl)](https://www.nuget.org/packages/Xrpl/)

# XrplCSharp

A pure C# implementation for interacting with the XRP Ledger, the `XrplCSharp` library simplifies the hardest parts of XRP Ledger interaction, like serialization and transaction signing, by providing native C# methods and models for [XRP Ledger transactions](https://xrpl.org/transaction-formats.html) and core server [API](https://xrpl.org/api-conventions.html) ([`rippled`](https://github.com/ripple/rippled)) objects.

`Xrpl` neither signs nor submits for Xahau (network ids 21337 and 21338). For that there is a second client library in
this repository, [`Xahau`](#xahau); what `Xrpl` does instead is under [breaking changes](#breaking-changes).

```csharp
// create a network client
using System.Diagnostics;
using Xrpl.Client;
using Xrpl.Models.Methods;
using Xrpl.Wallet;

var client = new XrplClient("wss://s.altnet.rippletest.net:51233");
await client.Connect();
Debug.WriteLine("CONNECTED");

// create a wallet on the testnet
XrplWallet testWallet = XrplWallet.Generate();
await WalletSugar.FundWallet(client, testWallet);
Debug.WriteLine(testWallet);
// public_key: ED3CC1BBD0952A60088E89FA502921895FC81FBD79CAE9109A8FE2D23659AD5D56
// private_key: -HIDDEN -
// classic_address: rBtXmAdEYcno9LWRnAGfT9qBxCeDvuVRZo

// look up account info
string account = "rBtXmAdEYcno9LWRnAGfT9qBxCeDvuVRZo";
AccountInfoRequest request = new AccountInfoRequest(account);
AccountInfo accountInfo = await client.AccountInfo(request).Typed();
Debug.WriteLine(accountInfo);
```

Every request also hands back the bytes the node actually sent, beside the typed
projection. The typed model is lossy by nature — it drops members it has no property
for — so anything that has to *show* or *verify* what a node said reads the raw text:

```csharp
// continuing from the example above
XrplResponse<AccountInfo> response = await client.AccountInfo(request);

AccountInfo typed = response.Result;                // the projection
string asTheNodeSentIt = response.Raw.ToString();   // byte for byte, as the node sent it
string status = response.Status;                    // the envelope reaches you too
```

Three ways to read the same call, depending on what you need:

```csharp
AccountInfo info = await client.AccountInfo(request).Typed();   // the projection alone
var (info, raw) = await client.AccountInfo(request);            // both
XrplResponse<AccountInfo> r = await client.AccountInfo(request); // the whole envelope
```

## Installation and supported versions

The `Xrpl` library is available on [NuGet](https://www.nuget.org/packages/Xrpl/). Install with `dotnet`:

```
dotnet add package Xrpl
```

The library targets .NET 10 and .NET 11, as do `Xrpl.Core` and `Xahau`. The base packages (`Xrpl.AddressCodec`, `Xrpl.BinaryCodec`, `Xrpl.Keypairs`) target .NET Standard 2.0 and 2.1.

## Features

Use `XrplCSharp` to build C# applications that leverage the [XRP Ledger](https://xrpl.org/). The library helps with all aspects of interacting with the XRP Ledger, including:

* Key and wallet management
* Serialization
* Transaction Signing

`XrplCSharp` also provides:

* A network client — See [xrpl.clients](https://staticbit-io.github.io/XrplCSharp/xrpl.clients.html) for more information.
* Methods for inspecting accounts — See [XRPL Account Methods](https://staticbit-io.github.io/XrplCSharp/xrpl.account.html) for more information.
* Codecs for encoding and decoding addresses and other objects — See [Core Codecs](https://staticbit-io.github.io/XrplCSharp/xrpl.core.html) for more information.

## [Reference Documentation](https://staticbit-io.github.io/XrplCSharp/)

See the complete [`XrplCSharp` reference documentation](https://staticbit-io.github.io/XrplCSharp/).


## Usage

The following sections describe some of the most commonly used modules in the `XrplCSharp` library and provide sample code.

### Network client

Use the `Xrpl.Client` library to create a network client for connecting to the XRP Ledger.

```csharp
using System.Diagnostics;
using Xrpl.Client;
using Xrpl.Models.Methods;
using Xrpl.Wallet;

var client = new XrplClient("wss://s.altnet.rippletest.net:51233");
await client.Connect();
Debug.WriteLine("CONNECTED");
```

### Manage keys and wallets

#### `Xrpl.Wallet`

Use the [`Xrpl.Wallet`](https://staticbit-io.github.io/XrplCSharp/xrpl.wallet.html) module to create a wallet from a given seed or via a [Testnet faucet](https://xrpl.org/xrp-testnet-faucet.html).

To create a wallet from a seed (in this case, the value generated using [`Xrpl.Keypairs`](#xrpl-keypairs)):

```csharp
using System.Diagnostics;
using Xrpl.Wallet;
// ...
string seed = "s";
XrplWallet wallet = XrplWallet.FromSeed(seed);
Debug.WriteLine(wallet);
// pub_key: ED46949E414A3D6D758D347BAEC9340DC78F7397FEE893132AAF5D56E4D7DE77B0
// priv_key: -HIDDEN-
// classic_address: rG5ZvYsK5BPi9f1Nb8mhFGDTNMJhEhufn6
```

To create a wallet from a Testnet faucet:

```csharp
using System.Diagnostics;
using Xrpl.Wallet;
XrplWallet testWallet = XrplWallet.Generate();
await WalletSugar.FundWallet(client, testWallet);
Debug.WriteLine(testWallet.ClassicAddress);
// Classic address: rEQB2hhp3rg7sHj6L8YyR4GG47Cb7pfcuw
```

#### `Xrpl.Keypairs`

Use the [`Xrpl.Keypairs`](https://staticbit-io.github.io/XrplCSharp/xrpl.core.keypairs.html) module to generate seeds and derive keypairs and addresses from those seed values.

Here's an example of how to generate a `seed` value and derive an [XRP Ledger "classic" address](https://xrpl.org/cryptographic-keys.html#account-id-and-address) from that seed.


```csharp
using System.Diagnostics;
using Xrpl.Wallet;
// ...
XrplWallet wallet = XrplWallet.Generate();
string publicKey = wallet.PublicKey;
string privateKey = wallet.PrivateKey;
Debug.WriteLine("Here's the public key:");
Debug.WriteLine(publicKey);
Debug.WriteLine("Here's the private key:");
Debug.WriteLine(privateKey);
Debug.WriteLine("Store this in a secure place!");
```

### Serialize and sign transactions

To securely submit transactions to the XRP Ledger, you need to first serialize data from JSON and other formats into the [XRP Ledger's canonical format](https://xrpl.org/serialization.html), then to [authorize the transaction](https://xrpl.org/transaction-basics.html#authorizing-transactions) by digitally signing it with the account's private key. The `XrplCSharp` library provides several methods to simplify this process.

```csharp
using System.Diagnostics;
using Xrpl.Models.Transactions;
using Xrpl.Models.Methods;
using Xrpl.Sugar;

string classicAddress = "rBtXmAdEYcno9LWRnAGfT9qBxCeDvuVRZo";
AccountInfoRequest request = new AccountInfoRequest(wallet.ClassicAddress);
AccountInfo accountInfo = await client.AccountInfo(request).Typed();

Payment tx = new Payment()
{
    Account = wallet.ClassicAddress,
    Destination = "rEqtEHKbinqm18wQSQGstmqg9SFpUELasT",
    Amount = new Xrpl.Models.Common.Currency { ValueAsXrp = 1 },
};

TransactionSummary response = await client.SubmitAndWait(tx, wallet);
Debug.WriteLine(response);
```

#### Get fee from the XRP Ledger

In most cases, you can specify the minimum [transaction cost](https://xrpl.org/transaction-cost.html#current-transaction-cost) of `"10"` for the `fee` field unless you have a strong reason not to. But if you want to get the [current load-balanced transaction cost](https://xrpl.org/transaction-cost.html#current-transaction-cost) from the network, you can use the `Fees` function:

```csharp
using System.Diagnostics;
using Xrpl.Models.Methods;
FeeRequest feeRequest = new FeeRequest();
Fee fee = await client.Fee(feeRequest).Typed();
Debug.WriteLine(fee);
// 10
```

#### Read transaction history through the `I` interfaces

A transaction that comes back from the ledger — `account_tx`, `tx`, `SubmitAndWait` — is a *response*
type: `NFTokenCreateOfferResponse`, not `NFTokenCreateOffer`. Matching on the request type compiles,
warns about nothing and finds nothing:

```csharp
foreach (TransactionSummary summary in history.Transactions)
{
    if (summary.Transaction is NFTokenCreateOffer request) { }  // never matches
    if (summary.Transaction is INFTokenCreateOffer offer)       // this is the one
    {
        Debug.WriteLine(offer.NFTokenID);
    }
}
```

Request and response types come in pairs that share an `I` interface — use those to read what the
ledger sent, and the request types only to send. Every pair has one, with no exceptions, and a
unit test holds the SDK to that.


## Xahau

The `Xahau` package is the client library of the [Xahau](https://xahau.network) network. Use it to read the ledger, to sign
and submit transactions, and to work with Hooks. It does not depend on `Xrpl`, and `Xrpl` does not sign or submit for
Xahau. Install the package of the network you work with, or both:

```bash
dotnet add package Xahau
```

It targets .NET 10 and .NET 11. The reference is in the [API documentation](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.html),
and complete programs are in [`Examples`](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples): a
[wallet](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples/Xahau.Wallet), a
[bot](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples/Xahau.Bot) and an
[explorer](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples/Xahau.Explorer).

### Connect and read

The network is always named: [`XahauNetwork.Mainnet`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.XahauNetwork.html)
(21337) or `XahauNetwork.Testnet` (21338). There is no default. The client refuses a node of another network.

```csharp
using Xahau.Client;
using Xahau.Models.Methods;

await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
await client.Connect();

string address = args[0];
XahauResponse<AccountInfoResponse> info = await client.Request<AccountInfoResponse>(
    new AccountInfoRequest { Account = address, Ledger = XahauLedgerSpecifier.Validated });
if (info.Result.AccountData!.Balance!.TryGetXah(out decimal xah))
    Console.WriteLine($"{xah} XAH");
```

### Send a first payment on the test network

The program reads the seed from the environment variable `XAHAU_SEED` and the destination from the command line.

For a key of your own on the test network, make a seed with `XrplKeypairs.GenerateSeed()` (namespace `Xrpl.Keypairs`), keep it
where you keep secrets and give it to the program in `XAHAU_SEED`. Do not write it into the code or a log. Its address is
`LedgerKey.FromSeed(seed).DerivedAddress`. The account needs test XAH: ask for it with `client.Fund(address)`, or use
the faucet page at <https://xahau-test.net>.

A node's first answer to a submission is preliminary. `SubmitAndWait` waits for the outcome, and says so when it cannot
learn it. A program can die while it waits, so it stores a record **before** anything is sent, and never sends again while an outcome is unknown.

```csharp
using System.Text.Json;
using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Wallet;
using Xrpl.Core;

const string record = "xahau-payment.pending.json";
if (File.Exists(record))
{
    Console.WriteLine($"An earlier payment is still open: {record}. Find out what became of it first.");
    return;
}

using LedgerKey key = LedgerKey.FromSeed(Environment.GetEnvironmentVariable("XAHAU_SEED")!);
XahauWallet wallet = new(key, XahauNetwork.Testnet);
await using XahauClient client = new("wss://xahau-test.net", XahauNetwork.Testnet);
await client.Connect();

Payment payment = new()
{
    Account = wallet.Account,
    Destination = args[0],
    Amount = XahauAmount.Xah(1m),
};

bool recorded = false;
XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (pending, stop) =>
{
    // Nothing is sent before this step ends. CreateNew refuses to overwrite the record of an open payment.
    await using FileStream file = new(record, FileMode.CreateNew, FileAccess.Write);
    recorded = true;
    await JsonSerializer.SerializeAsync(file, pending, cancellationToken: stop);
    file.Flush(flushToDisk: true);
});

XahauTransactionOutcome outcome;
try
{
    outcome = await client.SubmitAndWait(payment, wallet, options);
}
catch (XahauSubmittedException error)
{
    Console.WriteLine(error.Message);
    if (error is XahauOutcomeUnknownException unknown)
    {
        // Unknown is not failed: it may still be applied. Store what the wait has learned, and do not pay again.
        File.WriteAllText(record + ".new", JsonSerializer.Serialize(unknown.Pending));
        File.Move(record + ".new", record, overwrite: true);
    }
    // A used Sequence can mean that a replacement has paid: the record stays until a person has looked.
    else if (error is not XahauTransactionExpiredException { SequenceWasUsed: true })
        File.Delete(record);
    return;
}
catch (Exception error)
{
    // Every other exception of SubmitAndWait says that this call submitted nothing.
    Console.WriteLine($"Nothing was sent: {error.Message}");
    if (recorded)
        File.Delete(record);
    return;
}

Console.WriteLine($"{outcome.Outcome}: {outcome.Transaction.Result} in ledger {outcome.Transaction.LedgerIndex}");
File.Delete(record);
```

The record is a file in the current folder. Start the program from the same folder each time, or give a full path: otherwise
the open payment is not found, and it can be made again.

[`XahauSubmittedException`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.XahauSubmittedException.html)
covers the three endings after which something may have reached the network: failed, expired and unknown. For an expired
transaction, look at
[`SequenceWasUsed`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.XahauTransactionExpiredException.html)
before you pay again. Every other exception says that **this call** submitted nothing. One of them is about another call:
[`XahauDuplicateTransactionException`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.XahauDuplicateTransactionException.html)
says that the same client is submitting, or has submitted, the very same transaction. That one may be paying, so do not tell a
user that nothing was paid. Two equal payments that are filled in at the same moment are one transaction: for two, give each a
ticket, or start the second when the outcome of the first is known. Do not make a payment anew because the first one was
refused: it can still be applied. Wait for its outcome, or submit its signed bytes again.

To find out what became of a stored record, after a crash or an unknown outcome:

```csharp
XahauPendingTransaction pending = JsonSerializer.Deserialize<XahauPendingTransaction>(File.ReadAllText(record))!;
XahauTransactionOutcome later = await client.WaitForOutcome(pending);
```

`WaitForOutcome` submits nothing and ends with the same exceptions. Delete the record when it returns, on
`XahauTransactionFailedException`, and on `XahauTransactionExpiredException` whose `SequenceWasUsed` is `false`. After another
unknown outcome store its `Pending` in the record and ask again later. When `SequenceWasUsed` is `true`, or the record cannot
be read, look at the transactions of the account first, and delete the record only when you know what became of the payment.
An unreadable record does not show that nothing was sent.

For the main network use `XahauNetwork.Mainnet` and a node of it, such as `wss://xahau.network`. The
[wallet example](https://github.com/StaticBit-io/XrplCSharp/tree/release/Examples/Xahau.Wallet) also handles a damaged record
and two processes at once.

### Prices and payments

`Xahau.Quotes` says what an offer or a payment will do before it is sent, from one validated ledger and with the rules of
that ledger, without running hooks:
[`QuoteAsync`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Quotes.XahauQuoting.html) for one transaction or a
plan, `QuotePathsAsync` for the paths of a payment. A quote is no promise: what protects you are the limits in the
transaction. The [guide](https://staticbit-io.github.io/XrplCSharp/Xahau-Quotes-Guide.html) has complete programs, among them one that
never has more than one order on its way.

### What is supported

| Area | Support |
| --- | --- |
| Reading | transactions, ledger objects, metadata, hook executions and emissions; an unknown transaction keeps its JSON or bytes |
| Streams | ledgers, transactions, proposed transactions and the others, with Xahau models |
| Requests | the public methods of a node for what Xahau mainnet has enabled, including `account_namespace`, `hook_validate`, `simulate`, `server_definitions` |
| Payments and accounts | `Payment`, `AccountSet`, `SetRegularKey`, `SignerListSet`, `TrustSet`, `DepositPreauth`, `TicketCreate`, `Clawback`, `Invoke`, `Remit`, `SetRemarks` |
| Exchange and contracts | `OfferCreate`, `OfferCancel`, `Escrow*`, `PaymentChannel*`, `Check*`, `OracleSet`, `OracleDelete` |
| Xahau | `SetHook`, `URIToken*`, `ClaimReward`, `CronSet`, `Import`, `SetManifest` (relayed, not signed) |
| Quotes | what an offer or a payment does: result, amounts, offers, balances, plans of several transactions, paths that a node finds |
| Signing | one key, regular key, several signers, external signer, X-addresses |
| Hooks | install, update, delete, clear a namespace, trigger masks, hook and state ids |
| Import | read an XPOP, say what an `Import` would do, sign and submit it |
| Payment channel claims | XAH and tokens |

### Differences from the XRP Ledger that cost money

- **XRP burned on the XRP Ledger is not credited.** An `Import` can still create an account and copy keys, with a small
  starting bonus. See [`Import`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Models.Transactions.Import.html).
- **A payment channel claim names no network.** The same accounts and sequence give the same channel id on Xahau mainnet,
  on the test network and on the XRP Ledger. Use different keys for channels on different networks. See
  [`ChannelClaim`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Wallet.ChannelClaim.html).
- **A purchase of a URI token pays the whole `Amount`**, not the price of the token. See
  [`URITokenBuy`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Models.Transactions.URITokenBuy.html).
- **A check is cashed once**, also when it took less than its `SendMax`. See
  [`CheckCash`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Models.Transactions.CheckCash.html).
- **`Remit` ignores trust line limits**, and the sender pays the reserves of what it creates. See
  [`Remit`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Models.Transactions.Remit.html).
- **Hooks can reject a transaction** (`tecHOOK_REJECTED`), and the fee is taken. A hook on your own account can lock it. See
  [`HookExecutions`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Client.XahauTransactionFailedException.html)
  and [`SetHook`](https://staticbit-io.github.io/XrplCSharp/reference/Xahau.Models.Transactions.SetHook.html).
- **Bytes written to a socket directly are not checked.** `XahauClient` checks what it sends and hands out no socket. A socket
  of your own, or `client.connection.WebsocketSendAsync` of `Xrpl`, sends anything.

### What is not supported

- **Path finding in the library.** `QuotePathsAsync` asks a node with `ripple_path_find` and computes what each of its
  paths does.
- **Quotes of other transactions** than `OfferCreate` and `Payment`, and what a hook would do.
- **`url` subscriptions and `account_history_tx_stream`** have no model.
- **Admin methods and the `catalogue_*` methods.** They need an administrator of the node.
- **Trimming and native AOT.** The library uses reflection to read its tables and to write its classes.
- **Making an XPOP**, the proof that an `Import` carries, and burning XRP for it.
- **Transaction types that Xahau mainnet has not enabled**, such as those for NFTs, AMM and `AccountDelete`.

## Breaking changes

### `Xrpl` 11.34.0

`Xrpl` neither signs nor submits for Xahau (network ids 21337 and 21338). It throws
[`ForeignNetworkException`](https://staticbit-io.github.io/XrplCSharp/reference/Xrpl.Client.Exceptions.ForeignNetworkException.html)
before anything is sent. Before, it signed with the codes of the XRP Ledger, which Xahau reads differently. **Migration:** use
`XahauWallet` and `XahauClient` of the package `Xahau`. Reading from a Xahau node with `XrplClient` still works, but its
binary answers are decoded wrongly.

`Xrpl` now depends on `Xrpl.Core`, and moved types keep their namespaces and are forwarded:

- The lowest `Xrpl` version that can stand next to `Xahau` is **11.34.0**. With an earlier one, code that uses a moved type
  does not compile (`CS0433`, or `CS0121` for an extension method). NuGet cannot express this, so it does not warn.
- Update an application through its package or its `.deps.json`. New DLLs copied beside an old manifest fail with
  `FileNotFoundException` for `Xrpl.Core`.

## Contributing

If you want to contribute to this project, see [CONTRIBUTING.md].

### Mailing Lists

We have a low-traffic mailing list for announcements of new `XrplCSharp` releases. (About 1 email per week)

+ [Subscribe to xrpl-announce](https://groups.google.com/g/xrpl-announce)

If you're using the XRP Ledger in production, you should run a [rippled server](https://github.com/ripple/rippled) and subscribe to the ripple-server mailing list as well.

+ [Subscribe to ripple-server](https://groups.google.com/g/ripple-server)


## License

The `XrplCSharp` library is licensed under the Apache License 2.0. See [LICENSE] for more information.


[CONTRIBUTING.md]: https://github.com/StaticBit-io/XrplCSharp/blob/dev/CONTRIBUTING.md
[LICENSE]: https://github.com/StaticBit-io/XrplCSharp/blob/dev/LICENSE

## Repository Credit

This project is originally based on work by [Chris Williams](https://github.com/chriswill), and descends from the [`XrplCSharp`](https://github.com/Transia-RnD/XrplCSharp) C# port by [Denis Angell](https://github.com/dangell7) ([Transia-RnD](https://github.com/Transia-RnD)).

Currently maintained and developed by [StaticBit-io](https://github.com/StaticBit-io).
