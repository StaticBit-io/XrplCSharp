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
- Create accounts with `XahauStand.FundAsync`. Every call makes a new one, and calls from classes that run in parallel are safe. Do not send transactions from the genesis account yourself: they would compete with the funding for its `Sequence`.
- Send transactions with `XahauStand.SubmitAsync`. The node fills in the missing fields and signs, and the call returns after the ledger is validated.
- Do not call `SubmitAsync` for one sender in parallel: the node would give the transactions the same `Sequence`. Calls for different senders are safe.
- Do not take every refusal as final. The node tries a transaction it refused with a `ter`, `tef` or `tel` code again in the next five ledgers.
- Raise the number in `.ci-config/xahau-expected-tests.txt`. The CI job fails until it matches.

## Expected tests

The CI job `integration-xahau` compares its results with `.ci-config/xahau-expected-tests.txt`. The number of tests that ran must be exactly the one in the file: fewer means that tests got lost, and more means that the number has to be raised. A test that is skipped or inconclusive must be listed there with a reason, and its line must be removed when the test runs again. Without this check, a filter that matches nothing or a stand without an amendment would pass.

## Genesis ledger

The node starts from `.ci-config/xahau-genesis.json`, which holds the funded account, the fees and the amendments. Generate it again after every change of `Xahau/Protocol/source.json`:

```bash
python .ci-config/generate-xahau-genesis.py
```

A new release also needs the new `XAHAUD_RELEASE` and `XAHAUD_SHA256` in `.ci-config/Dockerfile.xahaud`. The unit test `TestUStandImage` fails while they differ from `source.json`.

The governance and reward hooks of mainnet are not installed.
