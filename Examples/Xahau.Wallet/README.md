# Xahau wallet

A console wallet built on the [`Xahau`](../../Xahau) library: balance, a transfer of XAH or of a token, and history. Its main
subject is what a program has to do when it does not learn what became of a payment.

## Run

```bash
dotnet run --project Examples/Xahau.Wallet -- balance rAccount...
dotnet run --project Examples/Xahau.Wallet -- history rAccount... --limit 50

# The seed comes from XAHAU_SEED, or is asked for without being shown.
dotnet run --project Examples/Xahau.Wallet -- send rReceiver... 12.5
dotnet run --project Examples/Xahau.Wallet -- send rReceiver... 3 --currency USD --issuer rIssuer... --tag 7

dotnet run --project Examples/Xahau.Wallet -- resume rSender...
```

The test network is the default. The main network has to be named with `--network mainnet`, and then the wallet shows the
network, sender, destination, amount and fee and sends only after you type `yes`. `--server` names a node.

The record of a pending transaction is kept in `xahau-examples` in the folder of the user for application data
(`%LOCALAPPDATA%` on Windows, `~/.local/share` on Linux), so it is found from wherever the wallet is started; its path is
printed. `--state` names another folder, and then `resume` needs the same one.

## Test XAH

The test network has a faucet at <https://xahau-test.net>. For programs it takes `POST https://xahau-test.net/accounts`, which
the library does for an address of your own:

```bash
dotnet run --project Examples/Xahau.Wallet -- faucet rAccount...
```

In code that is `await client.FundAsync(address)`, for the test network only. By hand, use the page of the faucet. There is no
faucet for the main network.

The examples come with no seed. One that they can use is made by `XrplKeypairs.GenerateSeed()` (`Xrpl.Keypairs`, which the
library brings along), and `LedgerKey.FromSeed(seed).DerivedAddress` is its address. According to the documentation of the
faucet, `POST https://xahau-test.net/accounts` with an empty body answers with a new funded account and its secret.

Addresses are classic ones (`r...`): **X-addresses are not supported**. Nor are **regular keys**: the account that sends is
the one of the seed.

## Keys

The seed is never an argument: a command line is kept in the history of the shell and other processes of the machine can read
it. It is not printed or written to a file. An environment variable is read by every process that you start from the same
shell, so set it for the one run, or type the seed at the prompt. A real application keeps its key in a key store or an
external signer (`LedgerKey.FromExternalSigner`).

## Outcomes

A node's answer to a submission is preliminary. `SubmitAndWait` ends only in one of these ways, and the wallet handles each:

| Outcome | Exit code | What the wallet does |
| --- | --- | --- |
| Succeeded: in a validated ledger | 0 | Prints what was **delivered**, from the metadata. |
| Failed: a `tec` result in a ledger (fee taken), or malformed (no fee) | 1 | Prints the result and what hooks said. |
| Nothing was sent: a check, the answer "no", an error before the submission, or one with which the library says that nothing was submitted | 2 | Says why, and removes the record that this run has stored. |
| Expired: the last ledger passed without it | 3 | Says so. When another transaction has used its `Sequence`, warns and keeps the record. |
| **Unknown** | 4 | Keeps the record and sends nothing. |

Unknown is not failure: the payment may be in a ledger, or still get into one. **Sending it again is how a payment happens
twice**, because a new transaction gets a new `Sequence`. So the wallet writes a record
(`xahau-wallet-<network>-<account>.pending.json`) **before** it submits. The library makes it and gives it to the wallet once the
transaction is signed, and sends nothing before the wallet has stored it:

```csharp
XahauSubmitOptions options = XahauSubmitOptions.RecordWith((pending, stop) => store.SaveAsync(pending, stop));
XahauTransactionOutcome outcome = await client.SubmitAndWait(payment, wallet, options);
// After a crash:
XahauTransactionOutcome later = await client.WaitForOutcome(await store.LoadAsync());
```

The wallet removes the record only when the outcome is certain and nothing else may have paid, and `send` refuses while there is
one. After an expiry whose `Sequence` another transaction has used, look at `history` and remove the file yourself. `resume`
calls `WaitForOutcome`, which submits nothing. The record is also there after a crash or a second Ctrl+C.
An error of the wallet's own files or output after the submission, and any error in `resume`, ends with 4, and the record stays. Only one program
at a time works with a key: the wallet and the [bot](../Xahau.Bot/README.md) take the same lock
(`xahau-<network>-<account>.lock`), if they use the same `--state`.

One `catch` of `XahauSubmittedException` covers everything after which a payment may have been made. Any other exception of
`SubmitAndWait` says that this call submitted nothing, so the wallet removes the record and exits with 2. It relies on that
directly around the call and nowhere else.

If `resume` stays unknown, the node may no longer have the ledgers in question: use `--server` with one that has more history.
Delete the record by hand only after you have checked the account yourself.

## Tokens

- A receiver needs a trust line (`TrustSet`) to the issuer. The wallet looks first and sends nothing when there is none, because
  the ledger would refuse the payment and keep the fee. Xahau's `Remit` can deliver to an account without a line, at the
  sender's cost; this wallet does not use it.
- The look is no guarantee: a limit, a freeze or a hook of the receiver can still refuse the payment.
- The wallet sends no `SendMax`, so a token whose issuer charges a transfer fee is refused.
- A payment with the flag `tfPartialPayment` can succeed and deliver much less than its `Amount`. `history` shows what was
  delivered and marks such a payment `PARTIAL`. **Never credit an `Amount`.**

`decimal` and `XahauAmount` hold the amounts, never `double`. A token can have values that `decimal` cannot hold, so balances
are printed as the text the node sends.
