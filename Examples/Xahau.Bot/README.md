# Xahau bot

A bot that records every payment its account receives: it calls the `state` hook of a second account with `Invoke`, the hook
writes the hash of the payment into its state, and the bot reads the entry back.

It shows how to keep a subscription over reconnects without losing anything, how to call a hook and read what it wrote, and how
to act once for each event although the program can stop at any moment.

The bot does not trade. A program that does starts with the [guide of quotes](../../DocFx/Xahau-Quotes-Guide.md).

## Set up

Two accounts with test XAH (see the [wallet](../Xahau.Wallet/README.md#test-xah)): the **registry**, which gets the hook, and
the **bot**, which receives payments. Each recorded payment adds to the reserve of the registry.

**Give the hook an account that does nothing else.** It refuses every transaction that the account sends or receives without the
parameter `K`, payments included, until it is removed. `install` shows the network and the account and asks, and it does not
work on the main network.

```bash
# Once, with the seed of the registry in XAHAU_SEED or at the prompt
dotnet run --project Examples/Xahau.Bot -- install Tests/Xahau.Tests/Fixtures/Hooks/state.wasm

# With the seed of the bot
dotnet run --project Examples/Xahau.Bot -- --hook rRegistry...
```

`install` sets the hook with `HookMask.RunOnAllExcept(XahauTransactionType.SetHook)`: it runs on every transaction type, also
on those the network gets later, but not on `SetHook`. The `state` hook refuses whatever has no parameter `K`, a new type
included.

To remove the hook, sign this with the key of the registry and submit it (a `SetHook`, which the hook does not run on):

```csharp
await client.SubmitAndWait(
    new SetHook { Account = wallet.Account, Hooks = [HookOperation.Delete()] },
    wallet,
    XahauSubmitOptions.WithoutRecord);
```

The entries of the state stay, and so does their reserve.

The hook's source is [`state.wat`](../../Tests/Xahau.Tests/Fixtures/Hooks/state.wat). The test network is the default;
`--network mainnet` has to be named. A bot cannot ask before each transaction, so on the main network `--max-fee` (default
100,000 drops) is what limits the cost of one.

**One key, one process.** Two programs that send with the same key take the same `Sequence`, and their transactions
replace each other. The bot takes the lock of the wallet and does not start while the wallet or another bot has it. That
covers programs with the same `--state` on one machine. The seed is handled as in the [wallet](../Xahau.Wallet/README.md#keys).

## What it does after a lost connection or a restart

A stream does not repeat what happened while nobody listened, so the bot takes no data from a stream. The stream `ledger` only
says that there is something new, and what is new is read with `account_tx`, from the last ledger that was handled. That ledger
is kept in a file in `xahau-examples` in the folder of the user for application data, or in `--state`. A reconnect, a restart and a dropped message are then one and the same case. The client
reconnects by itself (`StopAfterMaxAttempts = false`) and the bot subscribes again in `OnConnected`. When the client has stopped
for good, for example because the address turns out to serve another network, the bot ends with exit code 1
(`IXahauClient.HasStopped`).

Before a payment is recorded the entry is looked for, so reading a ledger twice costs nothing. Without the file the bot starts
at the validated ledger, or at `--from`. A node that no longer has the ledgers to catch up on stops the bot with a message,
and so does a file that is ahead of the chain, as after a reset of the test network.

The state prevents a second entry, **not a second fee**: a bot that is killed, or stopped while an outcome is unknown, can send
the same `Invoke` again before the first one is in a ledger.

## Outcomes of the Invoke

| Outcome | What the bot does |
| --- | --- |
| Succeeded | Reads the entry and goes on. |
| Unknown | Waits with `WaitForOutcome` and sends nothing else meanwhile. |
| Expired | Takes the same payment up again with the next ledger. |
| Failed | Stops with exit code 1: sending again would cost a fee each time and fail again. |

The bot keeps no record of a pending `Invoke` (`XahauSubmitOptions.WithoutRecord`): writing the same entry twice does no harm. **An action that is not harmless to
repeat, a payment above all, needs the record that the [wallet](../Xahau.Wallet/README.md#outcomes) keeps.**

The first Ctrl+C finishes the transaction in flight and stops; when its outcome is unknown, the bot says so and stops. The
second Ctrl+C ends the process.

## Limits of the example

**Strangers can cost the bot money.** Anybody can send it a few drops, or tokens that are worth nothing, and each payment costs
a fee and reserve of the registry. `--min <XAH>` records only payments of XAH of at least that much.

The `state` hook is a test hook. It accepts a key from anyone who sends the registry an `Invoke`, so somebody else can write
the hash of a payment first and the bot takes it for done. A hook of a real service checks who calls it.
