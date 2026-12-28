# Integration tests of Xahau

The `TestI*` classes in this folder run against a standalone `xahaud` node in Docker. Its amendments are those enabled on Xahau mainnet, and its network ID is the mainnet one, 21337.

## Run the tests

```bash
docker compose -f .ci-config/docker-compose.xahau.yml up -d --build
dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI"
docker compose -f .ci-config/docker-compose.xahau.yml down
```

The stand can run next to the XRPL stands. It listens on the local machine only:

| Address | In the tests | Variable that replaces it | Use |
|---------|--------------|---------------------------|-----|
| `http://localhost:5105` | `XahauStand.Url` | `XAHAU_TEST_NODE_URL` | JSON-RPC with the admin role, for `XahauStand` itself |
| `ws://localhost:6106` | `XahauStand.WebSocketUrl` | `XAHAU_TEST_NODE_WS_URL` | WebSocket with the admin role, for a client |

For a stand on other ports, set both variables. They must point to the same node.

## Write a test

- Start the class name with `TestI`. The CI job selects tests by it, and `TestU` would put the class into the unit tests.
- Connect a `XahauClient` with `XahauStand.WebSocketUrl` and `XahauNetwork.Mainnet`: the stand has the id of mainnet.
- Create accounts with `XahauStand.FundAsync`. Every call makes a new one, and calls from classes that run in parallel are safe. Do not send transactions from the genesis account yourself: they would compete with the funding for its `Sequence`.
- Send transactions with `XahauStand.SubmitAsync`. The node fills in the missing fields and signs, and the call returns after the ledger is validated.
- For a type that has a class in the library, make the transaction with the class and send it with `RequestStand.SendAsync`. It fills in and signs with the library, waits for the ledger, compares the result with the expected one and reads the transaction back in strict mode. `RequestStand.EntryAsync` reads a ledger object.
- Do not call `SubmitAsync` for one sender in parallel: the node would give the transactions the same `Sequence`. Calls for different senders are safe.
- Do not take every refusal as final. The node tries a transaction it refused with a `ter`, `tef` or `tel` code again in the next five ledgers.
- Raise the number in `.ci-config/xahau-expected-tests.txt`. The CI job fails until it matches.

### Quotes against the ledger

A `TestIQuote*` test says what a quote of `Xahau.Quotes` shows and proves it on the stand: `QuoteStand` quotes a plan of offers and payments, sends it into the one ledger that was quoted, and holds every quote against the metadata (`../QuoteComparison.cs`) and the state after the last one against that ledger.

To add a case, write a function that makes a `QuoteScene` and give it to one of:

| Method | The last transaction of the plan |
|--------|----------------------------------|
| `AppliedAsync` | is in the ledger as quoted |
| `NotAppliedAsync` | is refused with the code of its quote, and changes nothing |
| `HookDivergesAsync` | differs from its quote because of a hook, in the way that the case asserts |

The function is called anew for each attempt, so it makes new accounts each time: take them from a `QuoteWorld`, and prepare them with `DoAsync`, which sends each step into one ledger. A scene carries the transactions without `Fee`, `Sequence` and `LastLedgerSequence`, and a `Touches` action that asserts that the case is what it says it is. Wrap it in `QuoteStand.Unreserved` when the quote has to have no reservation.

A plan with several senders lands in the planned order only now and then, because the node orders accounts by a hash. Prefer one sender.

A class has to stay under five minutes: a case takes about half a minute.

### Hooks

`HookFixtures.InstallAsync` puts one of the hooks in `Fixtures/Hooks` on an account: `HookFixture.Accept`, `Reject` or `State`. See [their README](../Fixtures/Hooks/README.md) for what they do and how they are built.

### Proofs for Import

`XpopFixtures.Create` makes a proof (XPOP) at the time of the test, so nothing in the repository expires. Pass it a signed XRP Ledger transaction from `XpopFixtures.Sign`, and use the result as the `Blob` of an `Import`:

- `OperationLimit` must be the network ID of the stand, 21337. The transaction must not have a `NetworkID`, because that of the XRP Ledger is 0.
- The same key must sign the transaction and the `Import`.
- `Fee` must be above zero, and `Sequence` above that of the account's previous import.

The validators and the publisher of their list are invented. Their keys are public test keys, derived in `Tools/XahauXpop/TestKeys.cs`. Only the stand trusts the publisher, through `.ci-config/xahaud-validators.txt`. Never add this key to another node.

To get a proof as a file, run `dotnet run --project Tools/XahauXpop -- create <transaction.json> tesSUCCESS --seed <seed>`.

Sign only with throwaway seeds of the stand, both here and with `XpopFixtures.Sign`. The inner transaction is a real XRP Ledger transaction, and anyone who has the proof can read it. If the account exists on XRPL mainnet, the transaction is valid there too.

Almost every fault in a proof gives `temMALFORMED`. To test for one of them, look for its message with `XahauStand.LogAsync` as well. It returns `null` when `XAHAU_TEST_NODE_URL` is set.

## Expected tests

The CI job `integration-xahau` compares its results with `.ci-config/xahau-expected-tests.txt`. The number of tests that ran must be exactly the one in the file: fewer means that tests got lost, and more means that the number has to be raised. A test that is skipped or inconclusive must be listed there with a reason, and its line must be removed when the test runs again. Without this check, a filter that matches nothing or a stand without an amendment would pass.

## Genesis ledger

The node starts from `.ci-config/xahau-genesis.json`, which holds the funded account, the fees and the amendments. Generate it again after every change of `Xahau/Protocol/source.json`:

```bash
python .ci-config/generate-xahau-genesis.py
```

A new release also needs the new `XAHAUD_RELEASE` and `XAHAUD_SHA256` in `.ci-config/Dockerfile.xahaud`. The unit test `TestUStandImage` fails while they differ from `source.json`.

The governance and reward hooks of mainnet are not installed.
