# Xahau bot

A bot that records every payment its account receives: it calls the `state` hook of a second account with `Invoke`, the hook
writes the hash of the payment into its state, and the bot reads the entry back.

It shows how to keep a subscription over reconnects without losing anything, how to call a hook and read what it wrote, and how
to act once for each event although the program can stop at any moment.

## Set up

Two accounts with test XAH (see the [wallet](../Xahau.Wallet/README.md#test-xah)): the **registry**, which gets the hook, and
the **bot**, which receives payments. Each recorded payment adds to the reserve of the registry.

```bash
# Once, with the seed of the registry in XAHAU_SEED or at the prompt
dotnet run --project Examples/Xahau.Bot -- install Tests/Xahau.Tests/Fixtures/Hooks/state.wasm

# With the seed of the bot
dotnet run --project Examples/Xahau.Bot -- --hook rRegistry...
```

The hook's source is [`state.wat`](../../Tests/Xahau.Tests/Fixtures/Hooks/state.wat). The test network is the default;
`--network mainnet` has to be named. A bot cannot ask before each transaction, so on the main network `--max-fee` (default
100,000 drops) is what limits the cost of one.

**One bot, one key, one process.** Two programs that send with the same key take the same `Sequence`, and their transactions
replace each other. The seed is handled as in the [wallet](../Xahau.Wallet/README.md#keys).

## What it does after a lost connection or a restart

A stream does not repeat what happened while nobody listened, so the bot takes no data from a stream. The stream `ledger` only
says that there is something new, and what is new is read with `account_tx`, from the last ledger that was handled. That ledger
is kept in a file in `--state`. A reconnect, a restart and a dropped message are then one and the same case. The client
reconnects by itself (`StopAfterMaxAttempts = false`) and the bot subscribes again in `OnConnected`.

Before a payment is recorded the entry is looked for, so reading a ledger twice costs nothing. Without the file the bot starts
at the validated ledger, or at `--from`. A node that no longer has the ledgers to catch up on stops the bot with a message.

## Outcomes of the Invoke

| Outcome | What the bot does |
| --- | --- |
| Succeeded | Reads the entry and goes on. |
| Unknown | Waits with `WaitForOutcome` and sends nothing else meanwhile. |
| Expired | Takes the same payment up again with the next ledger. |
| Failed | Stops with exit code 1: sending again would cost a fee each time and fail again. |

The bot keeps no record of a pending `Invoke`: writing the same entry twice does no harm. **An action that is not harmless to
repeat, a payment above all, needs the record that the [wallet](../Xahau.Wallet/README.md#outcomes) keeps.**

The first Ctrl+C finishes the transaction in flight and stops; the second ends the process.

## Limits of the example

The `state` hook is a test hook. It accepts a key from anyone who sends the registry an `Invoke`, so somebody else can write
the hash of a payment first and the bot takes it for done. A hook of a real service checks who calls it.
