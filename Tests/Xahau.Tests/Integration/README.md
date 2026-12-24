# Integration tests of Xahau

The `TestI*` classes in this folder run against a standalone `xahaud` node in Docker. Its amendments are those enabled on Xahau mainnet, and its network ID is the mainnet one, 21337.

## Run the tests

```bash
docker compose -f .ci-config/docker-compose.xahau.yml up -d --build
dotnet test Tests/Xahau.Tests/Xahau.Tests.csproj --settings test.runsettings --filter "FullyQualifiedName~.TestI"
docker compose -f .ci-config/docker-compose.xahau.yml down
```

The stand can run next to the XRPL stands. It listens on the local machine only:

| Address | Use |
|---------|-----|
| `http://localhost:5105` | JSON-RPC with the admin role, used by `XahauStand` |
| `ws://localhost:6106` | WebSocket with the admin role |

Set `XAHAU_TEST_NODE_URL` to the HTTP address of a stand on another port.

## Write a test

- Start the class name with `TestI`. The CI job selects tests by it, and `TestU` would put the class into the unit tests.
- Create accounts with `XahauStand.FundAsync`. Every call makes a new one, and calls from classes that run in parallel are safe. Do not send transactions from the genesis account yourself: they would compete with the funding for its `Sequence`.
- Send transactions with `XahauStand.SubmitAsync`. The node fills in the missing fields and signs, and the call returns after the ledger is validated.
- Raise the number in `.ci-config/xahau-expected-tests.txt`.

## Expected tests

The CI job `integration-xahau` compares its results with `.ci-config/xahau-expected-tests.txt`. It fails if fewer tests ran than the file says, or if a test was skipped or inconclusive and the file does not list it. Without this check, a filter that matches nothing or a stand without an amendment would pass.

## Genesis ledger

The node starts from `.ci-config/xahau-genesis.json`, which holds the funded account, the fees and the amendments. Generate it again after every change of `Xahau/Protocol/source.json`:

```bash
python .ci-config/generate-xahau-genesis.py
```

A new release also needs the new `XAHAUD_RELEASE` and `XAHAUD_SHA256` in `.ci-config/Dockerfile.xahaud`. `TestIStand` fails while the stand and `source.json` disagree.

The governance and reward hooks of mainnet are not installed.
