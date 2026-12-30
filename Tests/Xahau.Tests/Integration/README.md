# Integration tests of Xahau

The `TestI*` classes in this folder run against a standalone `xahaud` node in Docker. Its amendments are those enabled on Xahau mainnet, and its network ID is the mainnet one, 21337.

## Run the tests

```bash
docker compose -f .ci-config/docker-compose.xahau.yml up -d --build
dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI&TestCategory!=Large"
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

The function is called anew for each attempt, so it makes new accounts each time: take them from a `QuoteWorld`, and prepare them with `DoAsync`, which sends each step into one ledger. `AccountsAsync(count, other, above)` chooses on which side of another account they are, which is the low account of a line.

A scene carries the transactions without `Fee`, `Sequence` and `LastLedgerSequence`, one `Expect` for each, and a `Touches` action for the rest of what the case says. An `Expect` holds what the metadata of the ledger cannot prove: `IsFilled` or `IsDeliveredInFull`, `ForecastTotal` as an exact number, the reason of each change of an offer, and, where there are any, the reservations and the uncertain accounts; none are expected otherwise. Write its numbers by hand from the rules, not from what the library answers.

An attempt is thrown away only when it was too late or out of order. Every other refusal of what the quote applies fails the test. The output names the secrets of the accounts of each lost attempt and of a failure; put them into `QuoteWorld.Replay` to build the scene again on a fresh stand.

A plan with several senders lands in the planned order only now and then, because the node orders accounts by a hash. Prefer one sender. A plan in which a `tec` other than `tecKILLED` is followed by another sender never lands: the node tries such a transaction again after the others, so the harness fails it at once. The tickets of one account do not depend on one another, so give their transactions in the order of the tickets.

A class, except the large ones below, has to stay under five minutes: a case takes about half a minute.

### Large books

The classes with `[TestCategory("Large")]` (`TestIQuoteLarge*`) quote against books of up to 400 offers, the scenarios of `CrossingLimits_test.cpp` and `ReducedOffer_test.cpp` of the node. They are not part of the shards: the workflow `xahau-stand-large.yml` runs them, started by hand before each release and when the pin of the node moves, and compares the run with `.ci-config/xahau-large-expected-tests.txt`. A new large case raises the number there, not in `xahau-expected-tests.txt`. Run them against a local stand with `--filter "TestCategory=Large"`.

Such a scene sets `Options = LargeBooks.Deep`, since a market reads 50 offers of a book unless told otherwise. A transaction that may change more than a ledger takes is given to `QuoteStand.AboveBoundAsync`, which asserts that the quote is refused and returns what the node made of it.

### Hooks

`HookFixtures.InstallAsync` puts one of the hooks in `Fixtures/Hooks` on an account, such as `HookFixture.Accept`, `Reject`, `State` or `Count`. See [their README](../Fixtures/Hooks/README.md) for what they do and how they are built. With several positions, or other triggers than all but `SetHook`, give it the operations of `HookFixtures.Create` or `HookOperation.Install`. The first account that creates a code decides the triggers of its `HookDefinition`, so a case that depends on them takes a code of its own with `HookFixture.RejectAs`.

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

CI runs the stand tests in two shards with a stand each, the jobs `integration-xahau (1/2)` and `(2/2)`. `.ci-config/xahau-integration-shards.txt` names the classes of the first, and the second takes every other one, so a new class is never left out. A shard has 18 minutes and a class 5: split a class that takes longer. To run one shard locally, pass what `.ci-config/integration-shard-filter.sh <n> .ci-config/xahau-integration-shards.txt 'FullyQualifiedName~.TestI&TestCategory!=Large'` prints to `--filter`.

The job `integration-xahau` compares the results of both shards with `.ci-config/xahau-expected-tests.txt`. The number of tests that ran must be exactly the one in the file: fewer means that tests got lost, and more means that the number has to be raised. A test that is skipped or inconclusive must be listed there with a reason, and its line must be removed when the test runs again. Without this check, a filter that matches nothing or a stand without an amendment would pass.

## Genesis ledger

The node starts from `.ci-config/xahau-genesis.json`, which holds the funded account, the fees and the amendments. Generate it again after every change of `Xahau/Protocol/source.json`:

```bash
python .ci-config/generate-xahau-genesis.py
```

A new release also needs the new `XAHAUD_RELEASE` and `XAHAUD_SHA256` in `.ci-config/Dockerfile.xahaud`. The unit test `TestUStandImage` fails while they differ from `source.json`.

The governance and reward hooks of mainnet are not installed.
