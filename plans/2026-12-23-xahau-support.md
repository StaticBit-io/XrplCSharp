# Xahau support Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `Xahau` package that reads, signs and submits everything a user can do on Xahau, next to an `Xrpl` package whose API and bytes do not change.

**Architecture:** The codec takes its protocol tables as an argument. Transport, JSON base and keys move to a new `Xrpl.Core`. `Xrpl` and `Xahau` are independent libraries on top of it, each with its own models, client and wallet.

**Tech Stack:** .NET 10/11, `netstandard2.0` for the codec, System.Text.Json, MSTest, Docker, GitHub Actions.

**Spec:** `specs/2026-12-23-xahau-support-design.md`, revision 3. Section numbers below refer to it.

## How this plan is organized

One pull request per task, all into `feat/xahau`. Tasks of phases 0 to 3 change code that exists, so they are given step by step. Tasks of phases 4 to 7 add new code on interfaces that phases 1 to 3 create; they fix files, signatures, tests and values. **Task 3.1 produces a list that may change names in phase 3. Whoever finishes it updates this plan in the same pull request.**

| Phase | Tasks | Waits for |
| --- | --- | --- |
| 0 Safety net | 0.1 CI, 0.2 package validation, 0.3 recorded bytes | |
| 1 Codec | 1.1 definitions, 1.2 context, 1.3 codec instance and currency | 0 |
| 2 Xahau base | 2.1 project and definitions, 2.2 vectors, 2.3 stand, 2.4 test hooks and XPOPs, 2.5 first watchers | 1 |
| 3 Core | 3.1 list and contracts, 3.2 boundary inside `Xrpl`, 3.3 move, 3.4 keys, 3.5 admission | 0; may run beside 2 |
| 4 Reading | 4.1 values, 4.2 transaction framework and hook metadata, 4.3 transaction models, 4.4 ledger objects, 4.5 client and admission, 4.6 RPC, 4.7 streams, 4.8 explorer | 2, 3 |
| 5 Sending | 5.1 field table and wallet, 5.2 autofill and fee, 5.3 submitting and its checks, 5.4 payments and DEX, 5.5 escrows, channels, claims, 5.6 `Remit`, `Invoke`, URI tokens, 5.7 refusals in `Xrpl`, 5.8 wallet and bot | 4 |
| 6 Hooks and the rest | 6.1 `SetHook`, 6.2 `Import`, 6.3 `SetManifest`, 6.4 rewards, cron, remarks, 6.5 coverage closed | 5 |
| 7 Finish | 7.1 watchers, 7.2 documentation, 7.3 packages and dry run, 7.4 merge | 6 |
| 8 Next feature | quoting for Xahau, specified separately | 7.4 |

## Global Constraints

- Branch from `feat/xahau`, pull request into `feat/xahau`. Never into `dev` before task 7.4.
- `dev` is merged into `feat/xahau` weekly and before each phase, through a pull request with a merge commit. The same week, `definitions-watch` and `release-watch` are started by hand with `gh workflow run --ref feat/xahau`: schedules work only on the default branch.
- `Xrpl` and `Xahau` never reference each other, directly or through another package.
- Definitions are an explicit argument. No static default, no `AsyncLocal`, inside the codec.
- `Xrpl.BinaryCodec` stays `netstandard2.0`, C# 9. `Xrpl.Core` and `Xahau` target `net10.0;net11.0`.
- No `InternalsVisibleTo` from `Xrpl.Core` to `Xrpl` or `Xahau`; only to test projects.
- `xahaud` release `2026.12.7-release+4453`, commit `22678ca`, binary SHA-256 `7a595793b3db47ca2406f69192085f7dd663e03f2781d5b9e3950c93432f3f1c`.
- Network ids: 21337 mainnet, 21338 testnet. Native code `XAH`.
- Names, fields, flags and rules come from the `xahaud` sources at that commit, not from our XRPL models.
- Tools and tests that run before `XahauClient` exists talk to the node with `HttpClient` and JSON-RPC. They do not reference `Xrpl`.
- Public interfaces below are contracts: access modifiers, nullability and cancellation as written.
- Unit test classes start with `TestU`, integration classes with `TestI`. MSTest `Assert` only.
- Explicit types instead of `var`; comments in English that say why; commits in conventional format, English, without AI attribution.
- On the owner's machine every build and test goes through `build-lock.ps1 run`. The commands below leave the wrapper out.

## Review Focus

1. **A transaction given as a dictionary with a typo in a nested field** (`HookParameters[0].HookParameter.HookParameterNam`): signing fails and names the path. Task 5.1.
2. **The node restarts during `SubmitAndWait` and comes back on another network:** the call ends with an unknown outcome that carries the hash, and `NetworkMismatchException` is the inner exception. Task 5.3.
3. **An issued `XRP` or `XAH` token in a book offer, a path or a trust line:** it keeps its issuer through model, JSON, bytes and back. Tasks 1.3, 4.1.
4. **A ledger with a transaction type newer than the SDK:** the explorer shows what there is and reads the transactions after it. Task 4.2.
5. **A hook that returns bytes that are not text, or a negative code:** both are shown correctly. Task 4.2.

---

# Phase 0. Safety net

### Task 0.1: CI for the feature branch

**Files:** Modify `.github/workflows/dotnet.test.yml`.

**Interfaces:** Produces the required check `integration` on pull requests into `feat/xahau`.

- [ ] **Step 1:** Add `feat/xahau` to `on.push.branches` and `on.pull_request.branches`.
- [ ] **Step 2:** In the `if` of both `integration-shard` and `integration`, replace `github.base_ref == 'release'` with `contains(fromJSON('["release", "feat/xahau"]'), github.base_ref)`. A push to `feat/xahau` runs the suite too: there is no merge queue that has tested the result, and two green pull requests can break each other.
- [ ] **Step 3:** Open the pull request. Expected: `build-and-lint`, `unit`, three `integration` shards and `integration` run and pass.
- [ ] **Step 4:** Commit `ci: run the full suite on pull requests into feat/xahau`.

Branch rules for `feat/xahau` are set by the owner: no force push; required checks `build-and-lint`, `unit`, `integration` and, from task 0.2 on, `compatibility`.

### Task 0.2: Package validation

**Files:** Modify `Xrpl/Xrpl.csproj`, `Base/Xrpl.BinaryCodec/Xrpl.BinaryCodec.csproj`, `Base/Xrpl.Keypairs/Xrpl.Keypairs.csproj`, `.github/workflows/dotnet.test.yml`. Create `Tests/PublishedConsumer/PublishedConsumer.csproj`, `Tests/PublishedConsumer/Program.cs`, `.ci-config/check-published-consumer.sh`.

**Interfaces:** Produces the CI job `compatibility`, used by every later task.

- [ ] **Step 1:** In each project set `EnablePackageValidation` to `true` and `PackageValidationBaselineVersion` to the published version: 11.32.1, 11.27.3, 11.27.0.
- [ ] **Step 2:** `PublishedConsumer` references the **published** `Xrpl` 11.32.1 package and uses: `new XrplClient(url, new XrplClient.ClientOptions { ... })`, `Connection.ConnectionOptions`, a handler on `OnLedgerClosed`, `XrplWallet.FromSeed` and `Sign`, `XrplBinaryCodec.Encode`, a caught `RippledException`, `Field.Account`, `connection.ChangeServer(url, connectionOptions)` in a lambda that is not run, `connection.requestManager.CreateRequest(...)` with its `XrplRequest`, `connection.connectionManager`, `connection.config`, `new RawJson(bytes, 0, n).Deserialize<Payment>()` with an issued amount. It prints one line for each and exits 0. It opens no connection.
- [ ] **Step 3:** The script builds it, overwrites the `Xrpl*.dll` files in its output with those of this repository's Release build **and adds any new assembly they need**, corrects `deps.json` accordingly, and runs it without rebuilding.
- [ ] **Step 4:** Check that the job can fail: rename a public member locally, run `dotnet pack Xrpl/Xrpl.csproj -c Release`. Expected: `CP0002`. Revert.
- [ ] **Step 5:** Add the job `compatibility`: Release build, `dotnet pack` of the three projects, the script. Commit `ci: compare the packages with the published ones`.

### Task 0.3: Recorded XRPL bytes

**Files:** Create `Tests/Xrpl.BinaryCodec.Test/TestURecordedBytes.cs`, `RecordedBytes.cs`, `Fixtures/RecordedInputs.json`, `Fixtures/RecordedBytes.json`; add both to the project as content.

The existing fixtures hold one `Payment`, five kinds of ledger object and six kinds of transaction. That is not enough: phase 1 changes `Issue`, bridges, `Number`, permissions and more, which none of them contains.

- [ ] **Step 1:** Collect `RecordedInputs.json`: everything in `CodecFixtures.json` and `DataDrivenTests.json`; the claims from `TestMain.cs` and `TestUBaseCodecRegressions.cs`; and at least one object of **every** transaction type and ledger entry type the SDK knows, from the fixtures of `Tests/Xrpl.Tests` or read from the CI stand and devnet.
- [ ] **Step 2:** Write the tests. `RecordedBytes.Compute` gives one entry for each pair of input and operation: `Encode`, `EncodeForSigning`, `EncodeForMultiSigning` for a fixed account, text of `Decode(Encode(x))`, `EncodeForSigningClaim`, `EncodeForSigningBatch`. An operation that throws is recorded with the exception's type name and does not stop the others.

```csharp
[TestMethod]
public void TestUEveryInput_GivesTheRecordedBytes()
{
    SortedDictionary<string, string> actual = RecordedBytes.Compute();
    SortedDictionary<string, string> expected = RecordedBytes.Load();
    CollectionAssert.AreEqual(expected.Keys, actual.Keys);
    foreach (string key in expected.Keys)
        Assert.AreEqual(expected[key], actual[key], key);
}

[TestMethod]
public void TestUInputs_CoverEveryTypeAndField()
{
    // Every TransactionType and LedgerEntryType of definitions.json, and every FieldType
    // that StObject can read, occurs in the inputs. Exceptions are listed here with a reason.
}
```

- [ ] **Step 3:** Create the file from the code as it is on `dev`. It is written when the environment variable `RECORD_BYTES` is `1`. CI never sets it.
- [ ] **Step 4:** Run `dotnet test Tests/Xrpl.BinaryCodec.Test --filter TestURecordedBytes`. Expected: PASS. Change one recorded byte by hand. Expected: FAIL that names the key. Restore it.
- [ ] **Step 5:** Commit `test(codec): record the bytes of every type`.

---

# Phase 1. Codec

### Task 1.1: `ProtocolDefinitions`

**Files:** Create `Base/Xrpl.BinaryCodec/ProtocolDefinitions.cs`, `ProtocolRules.cs`, `ProtocolDefinitionsException.cs`, `Tests/CodecFirstTouch/` (console, in the solution). Modify `Enums/Field.cs`, `Enums/Enumeration.cs`, `Enums/TransactionType.cs`, `Enums/LedgerEntryType.cs`, `Enums/EngineResult.cs`. Test `Tests/Xrpl.BinaryCodec.Test/TestUProtocolDefinitions.cs`, `Tests/Xrpl.BinaryCodec.Test/Fixtures/XahauDefinitions.json`.

**Interfaces:** Produces, in namespace `Xrpl.BinaryCodec`:

```csharp
public sealed class ProtocolRules
{
    public ProtocolRules(string nativeCurrencyCode, IEnumerable<string> decimalUInt64Fields, bool namedPermissions);
}

public sealed class ProtocolDefinitions
{
    public static ProtocolDefinitions Xrpl { get; }
    public static ProtocolDefinitions Parse(string json, ProtocolRules rules);
    public string NativeCurrencyCode { get; }
    public bool TryGetField(string name, out Field field);
    public bool TryGetField(int code, out Field field);
    public bool TryGetTransactionType(string name, out int code);
    public bool TryGetTransactionType(int code, out string name);
    // the same pair for LedgerEntryType and TransactionResult
    // throws nothing; a field from a parsed set is frozen: its setters throw
    internal bool IsDecimalUInt64(Field field);
    internal bool NamedPermissions { get; }
}
```

- [ ] **Step 1:** Write the failing tests:

| Test | Asserts |
| --- | --- |
| `TestUXrpl_WrapsTheStaticFields` | `TryGetField("Flags")` returns the same object as `Field.Flags` |
| `TestUParse_LeavesTheStaticTablesAlone` | name, code and object of every static entry in all four tables, and in `FieldType.Values`, are the same before and after `Parse` of the Xahau file |
| `TestUParse_Xahau` | `URITokenMint` is 45; code 45 is `URITokenMint`; `OracleSet` is 60; `HookOn` is a `Hash256` with `NthOfType` 20 and `Ordinal` `0x00050014`; `NativeCurrencyCode` is `XAH` |
| `TestUParse_EndMarkersAreSerialized` | both markers have `IsSerialised` true and headers `E1` and `F1` |
| `TestUParse_Rejects` | a repeated name, a repeated code, an unknown type `Foo`, and a native code that differs from the rules each throw `ProtocolDefinitionsException` that names the entry |
| `TestUParse_ServiceEntriesCannotBeWritten` | `Generic`, `Invalid`, `hash`, `index`, `taker_gets_funded`, `taker_pays_funded`, `Transaction`, `LedgerEntry`, `Validation`, `Metadata` are found by name and have `IsSerialised` false |
| `TestUParse_WithoutNativeCode` | the XRPL file, which has none, takes the code from the rules |
| `TestUParsedField_IsFrozen` | setting `FromJson` or `FromParser` throws; after every byte of `Header` was overwritten the codec still writes the right header |

- [ ] **Step 2:** Run them. Expected: compilation fails, the types do not exist.
- [ ] **Step 3:** Leave the constructors and `Add` methods as they are. Add internal factories that create a `Field`, `TransactionType`, `LedgerEntryType` or `EngineResult` without registering it; `Field` needs a private constructor for this. `Parse` uses the existing `FieldType` objects read-only, found by code through a fixed table, since the file says `UInt16` and the code `Uint16`. The serializer computes a header from the code instead of reading `Field.Header`.
- [ ] **Step 4:** `Xrpl` is a `Lazy` that first calls `RuntimeHelpers.RunClassConstructor` for `FieldType`, `Field`, `TransactionType`, `LedgerEntryType` and `EngineResult`, in this order.
- [ ] **Step 5:** Test the order of initialization in `TestUDefinitionsFirstTouch`, which starts `Tests/CodecFirstTouch` once per case with the case as argument: `xrpl`, `xahau`, `flags`, `decode`, `parallel` (16 threads, half of them on each set). Each encodes a fixture and prints the bytes.
- [ ] **Step 6:** Run the codec tests and `TestURecordedBytes`. Expected: PASS. Commit `feat(codec): protocol definitions as an object`.

### Task 1.2: The context reaches everything

**Files:** Modify `Binary/BinaryParser.cs`, `Binary/BufferParser.cs`, `Binary/StreamParser.cs`, `Binary/BinarySerializer.cs`, `Types/StObject.cs`, `Types/StArray.cs`, `Types/Amount.cs`, `Types/Issue.cs`, `Types/PathSet.cs`, `Types/XChainBridgeType.cs`, `Types/StReader.cs`, `ShaMapTree/ShaMap.cs`, `ShaMapTree/TransactionResult.cs`, `Enums/DelegatablePermissions.cs`. Create `XrplFacadeAttribute.cs`. Test `TestUDefinitionsContext.cs`.

**Interfaces:**
- Consumes: `ProtocolDefinitions`.
- Produces: `BinaryParser.Definitions`; `StObject.FromParser(BinaryParser, int?)` using it; `internal static StObject StObject.FromJson(JsonNode, ProtocolDefinitions, bool strict)`; `StObject.Definitions`; `internal` overloads with `ProtocolDefinitions` on every type in the list. Public overloads without it carry `[XrplFacade]`.

- [ ] **Step 1:** Write the failing tests. The Xahau set is the one from task 1.1.

| Test | Asserts |
| --- | --- |
| `TestUNestedObjectsAndArrays_EndWhereTheyShould` | a real `SetHook` blob with `Hooks`, `HookParameters` and `HookGrants` decodes and encodes back to the same bytes |
| `TestUTypeNames_ComeFromTheSet` | a `URITokenMint` blob gives `"TransactionType": "URITokenMint"` with the Xahau set and `XChainAddClaimAttestation` with the XRPL set |
| `TestUStrict_NamesThePath` | an unknown name inside `HookParameters[0].HookParameter` throws, and the message has the whole path |
| `TestULookup_ByForeignField` | a Xahau object with `ObjectID`: `obj[Field.Account]` works; reading, writing and `Has` with XRPL's `Field.AMMID`, which has the same code, throw `ProtocolMismatchException` |
| `TestUSpecialFields_BothWays` | `TransactionType`, `LedgerEntryType` and `TransactionResult` read as names and write from names and numbers, in both sets |
| `TestUNoInternalUseOfXrplStatics` | reads the IL of the assembly with `System.Reflection.Metadata`. No method without `[XrplFacade]` calls a facade, a conversion operator to `StObject` or `Currency`, `Field.Values`, `TransactionType.Values` and its siblings, `Currency.Xrp`, or the static end markers; creating a delegate counts as a call. Static constructors of the tables are allowed; compiler-generated methods inherit the attribute of the method they come from |

- [ ] **Step 2:** Run them. Expected: FAIL.
- [ ] **Step 3:** Replace the delegates in `EnsureDispatch` by a table per `ProtocolDefinitions`, in which the three type fields are recognized by name and not by the class of the field object: reader `(BinaryParser, int?)`, writer from JSON `(JsonNode, ProtocolDefinitions, bool strict)`. The public `Field.FromJson` and `Field.FromParser` stay as adapters over the XRPL table; on a field of a parsed set they throw.
- [ ] **Step 4:** Compare end markers by code. Pass `Definitions` to every nested parser. Go through the list in 4.3 of the spec and tick each entry in the pull request.
- [ ] **Step 5:** Run the codec tests and `TestURecordedBytes`. Expected: PASS. Commit `refactor(codec): pass the definitions explicitly`.

### Task 1.3: Currency and `ProtocolCodec`

**Files:** Modify `Types/Currency.cs`, `Types/Amount.cs`, `Types/Issue.cs`, `Util/CurrencyType.cs`, `XrplBinaryCodec.cs`. Create `ProtocolCodec.cs`. Test `TestUNativeCurrency.cs`, `TestUProtocolCodec.cs`.

**Interfaces:** `XrplBinaryCodec` keeps its overloads for `object`, `HashPrefix` and `SerializeJson`. Produces:

```csharp
public sealed class ProtocolCodec
{
    public ProtocolCodec(ProtocolDefinitions definitions);
    public ProtocolDefinitions Definitions { get; }
    public JsonNode Decode(string hex);
    public string Encode(JsonNode json);
    public string EncodeForSigning(JsonNode json);
    public string EncodeForMultiSigning(JsonNode json, string signingAccount);
    public string EncodeForSigningClaim(string channelId, ulong drops);
    // used by XrplBinaryCodec for its other prefixes and for SerializeJson
    internal string Serialize(JsonNode json, byte[] prefix, byte[] suffix, bool signingOnly);
}
```

- [ ] **Step 1:** Write the failing tests for currency. `Amount`, `Issue` and path steps have different forms, so each has its own table.

| Form | Set | Input | Expected |
| --- | --- | --- | --- |
| `Amount` | both | `"1000000"` | 8 bytes, native |
| `Amount` | XRPL | `XAH` with issuer and value | ISO bytes, issuer kept |
| `Amount` | Xahau | `XRP` with issuer and value | ISO bytes `58 52 50` at 12 to 14, issuer kept |
| `Amount` | Xahau | `XAH` with an issuer | throws |
| `Issue` | XRPL / Xahau | `{"currency":"XRP"}` / `{"currency":"XAH"}` | 20 zero bytes, and the same text back |
| `Issue` | Xahau | `XRP` with an issuer | ISO bytes and issuer |
| `Issue` | Xahau | `XRP` without an issuer | throws |
| path step | Xahau | currency `XAH` alone; currency `XRP` with issuer; issuer alone | type bytes `10`, `30`, `20`, each reads back |
| `Currency` | Xahau | empty string | zero bytes |
| `Currency` | both | bytes with the native code at 12 to 14 | text is the 40 hex digits, and encodes back to the same bytes |

The last row changes what the XRPL codec prints for such bytes. It follows rippled (`UintTypes.cpp`, `to_string`), is listed in `CHANGES.md` as a fix, and is the one change allowed in the recorded text.

- [ ] **Step 2:** Write `TestUTwoCodecsInParallel`: 8 threads encode a `Payment` for each network 10,000 times; every result equals the one computed alone.
- [ ] **Step 3:** Implement. `Currency` takes the native code when it is created and keeps its text. `XrplBinaryCodec` keeps its declaration, constructor and all members and calls a `ProtocolCodec` over `ProtocolDefinitions.Xrpl`.
- [ ] **Step 4:** Run all unit tests of the solution. Expected: PASS. Commit `feat(codec): a codec instance for each protocol`.

---

# Phase 2. The base of `Xahau`

### Task 2.1: Project and definitions

**Files:** Create `Xahau/Xahau.csproj`, `Xahau/Protocol/definitions.json`, `source.json`, `XahauProtocol.cs`, `XahauSource.cs`, `Tools/XahauProtocol/` (console), `Tests/Xahau.Tests/Xahau.Tests.csproj`, `Tests/Xahau.Tests/TestUProtocol.cs`, `Tests/Xahau.Tests/coverage.json`. Modify `XrplCSharp.sln`.

**Interfaces:** Produces:

```csharp
public static class XahauProtocol
{
    public static ProtocolDefinitions Definitions { get; }
    public static ProtocolCodec Codec { get; }
}
internal sealed record XahauSource(string Release, string Commit, string BinarySha256, string DefinitionsSha256,
    string NodeHash, uint LedgerIndex, IReadOnlyList<XahauAmendment> Amendments);
internal sealed record XahauAmendment(string Id, string Name, bool Enabled, bool EnabledInLedger, bool Retired);
```

The tool: `update <url> <release>` and `diff <url>`, exit codes 0, 1, 2 like `GenerateEnums`.

- [ ] **Step 1:** `definitions.json` holds the static sections only: `TYPES`, `FIELDS`, `LEDGER_ENTRY_TYPES`, `TRANSACTION_TYPES`, `TRANSACTION_RESULTS`, `TRANSACTION_FLAGS`, `TRANSACTION_FLAGS_INDICES`, `HOOK`, `native_currency_code`. `features` and `hash` depend on the node that answers, so they go to `source.json`. `DefinitionsSha256` is taken over the static sections with sorted keys.
- [ ] **Step 2:** `update` takes the commit from the release tag and the SHA-256 from the release asset's `digest` in the GitHub API, and compares it with the downloaded file. The asset is `https://github.com/Xahau/xahaud/releases/download/2026.12.7-release%2B4453/2026.12.7-release%2B4453`. `Retired` comes from `XRPL_RETIRE` in `features.macro`.
- [ ] **Step 3:** Decimal `UInt64` fields are `MaximumAmount`, `OutstandingAmount`, `MPTAmount`. Named permissions are off.
- [ ] **Step 4:** Tests: the hash in `source.json` matches the file, so that a pull request of the watcher needs no edit of numbers; `URITokenMint` is 45; `Xahau.dll` does not reference `Xrpl.dll`, nor the other way round.
- [ ] **Step 5:** `coverage.json` starts here with one entry for each enabled amendment: `{ amendment, applies, reason, operations: [{ name, succeeds, refused, effect }] }`. Every later task fills its part. Link the definitions into the codec tests and delete the copy there. Commit `feat(xahau): project, definitions and their source`.

### Task 2.2: Vectors

**Files:** Create `Tools/XahauVectors/` (console), `Tests/Xahau.Tests/Vectors/*.json`, `missing.txt`, `Tests/Xahau.Tests/NodeJson.cs`, `TestUVectors.cs`.

**Interfaces:** Produces the format `{ "kind", "type", "network", "ledger", "hash", "blob", "json" }`, `kind` being `tx`, `meta` or `entry`; `internal static JsonNode NodeJson.Normalize(JsonNode json, ProtocolDefinitions definitions)`.

- [ ] **Step 1:** The tool uses API version 2. Transactions and metadata: `ledger { transactions, expand }`, once as JSON and once with `binary`, paired by position in the ledger and checked by hash. Ledger objects: `ledger_entry` for the indexes named in `AffectedNodes`, at the same ledger, as JSON and binary, because reading the whole state needs an administrator on this network. It keeps up to 20 of each type, preferring different sets of fields, and takes a list of ledgers, so a run can be repeated.
- [ ] **Step 2:** `Normalize` removes the members listed in 4.4 of the spec, puts `Amount` back where API 2 shows only `DeliverMax`, and turns hexadecimal `UInt64` values, found by the type of the field, into numbers. Each rule has a test of its own.
- [ ] **Step 3:** Tests per vector: normalized `Decode(blob)` equals the normalized JSON; `Encode(Decode(blob))` gives `blob`; for `tx`, SHA-512Half of `54584E00` and the blob is `hash`.
- [ ] **Step 4:** A readable type without a vector must be in `missing.txt` with the task that will supply it. Tasks of phases 5 and 6 remove their lines. Commit `test(xahau): vectors from the network`.

### Task 2.3: Stand

**Files:** Create `.ci-config/Dockerfile.xahaud`, `docker-compose.xahau.yml`, `xahaud.cfg`, `xahaud-validators.txt`, `generate-xahau-genesis.py`, `xahau-genesis.json`, `xahau-expected-tests.txt`; `Tests/Xahau.Tests/Integration/XahauStand.cs`, `TestIStand.cs`, `README.md`. Modify `dotnet.test.yml`.

**Interfaces:** Produces the stand at `ws://localhost:6106` (admin) and `http://localhost:5105`; `XahauStand.Url`, overridden by `XAHAU_TEST_NODE_URL`; `Task<TestAccount> XahauStand.FundAsync(ulong drops)`; `Task<JsonNode> XahauStand.SubmitAsync(JsonObject tx, string secret)`, signed by the node; the CI job `integration-xahau`.

- [ ] **Step 1:** The Dockerfile downloads the asset of task 2.1 and checks the SHA-256. Ports are published to `127.0.0.1` only. A ledger acceptor closes a ledger every 4 seconds.
- [ ] **Step 2:** The node starts with `-a --ledgerfile xahau-genesis.json`. The script makes the file from `cfg/genesis.json` of the release: the funded account `rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh`, and all amendments with `EnabledInLedger`, retired ones included. Do not start with `--start`: a node with id 21337 would then activate `XahauGenesis` in the first ledger and disable this account (`Application.cpp:1777`, `Change.cpp:760`).
- [ ] **Step 3:** `TestIStand` checks: `network_id` 21337; `native_currency_code` `XAH`; the ledger object `Amendments` equals the list of `source.json`; the static definitions equal ours; **a new account is funded and can pay another one**.
- [ ] **Step 4:** Add the job. It fails when fewer tests ran than the number in `xahau-expected-tests.txt`, or when one was inconclusive and is not listed there. `integration` gets it in `needs`, **and its script checks both results**: it uses `always()` and looks at one result by name today. It runs under the same conditions as `integration-shard`.
- [ ] **Step 5:** Prove it: a commit with a failing Xahau test turns `integration` red. Remove it. Commit `ci(xahau): standalone node and its shard`.

### Task 2.4: Hooks and XPOPs for tests

**Files:** Create `Tests/Xahau.Tests/Fixtures/Hooks/{accept,reject,state}.wasm` with their sources and `README.md`; `Tools/XahauXpop/` (console); `Tests/Xahau.Tests/Integration/HookFixtures.cs`, `XpopFixtures.cs`.

**Interfaces:** Produces `Task HookFixtures.InstallAsync(string account, string secret, HookFixture hook)`, through JSON signed by the node; `XpopFixtures.Create(JsonObject innerTransaction, string innerResult)`.

- [ ] **Step 1:** `accept`, `reject` with the text `refused by test hook`, and `state`, which writes one entry per call under the key in the parameter `K`. Take the first two from `src/test/app/SetHook_wasm.h` of the release, with their licence notice. `hook_validate` accepts all three.
- [ ] **Step 2:** The XPOPs in `xahaud`'s tests expired on 30 April 2024, and the node checks the date first. The tool builds new ones: its own publisher and validator keys, committed and marked as test keys, a list valid for a year from the time of the test, a signed inner XRPL transaction and validations of an invented ledger. The format follows `Import.cpp`. The publisher key is in `xahaud-validators.txt`, section `[import_vl_keys]`.
- [ ] **Step 3:** Integration tests: each hook can be installed and does what it should; `Import` of a created XPOP gives `tesSUCCESS`; one with an expired list gives `temMALFORMED`. Commit `test(xahau): hooks and import proofs for the stand`.

### Task 2.5: First watchers

**Files:** Modify `.github/workflows/definitions-watch.yml`, `release-watch.yml`. Create `.ci-config/xahau-release-watch.sh`.

- [ ] **Step 1:** Add the input `target` (`all`, `xrpl`, `xahau`), the input `dry_run`, which writes no issue, branch or pull request, and one input per watcher that replaces what it compares with. Add `issues: write` to `definitions-watch`.
- [ ] **Step 2:** Definitions: `diff` against `https://xahau.network` and against the stand; amendments by id, including those that disappeared. A difference makes the job red and opens or comments an issue labelled `xahau-definitions`.
- [ ] **Step 3:** Release: the newest release of `Xahau/xahaud` that is not a prerelease against `source.json`. A newer one runs `update`, regenerates the genesis file, starts the stand and opens a pull request. Its base is a variable at the top of the file: `feat/xahau` now, `dev` from task 7.4 on.
- [ ] **Step 4:** Start each by hand on the branch with `dry_run`: once as it is, expected green; once with changed input, expected red: a definitions file without one field, and an invented release number. Links in the pull request. Commit `ci(xahau): watch releases, definitions and amendments`.

---

# Phase 3. `Xrpl.Core`

### Task 3.1: List and contracts

**Files:** Create `specs/2026-12-23-xrpl-core-types.md`.

- [ ] **Step 1:** For every type in `Xrpl/Client`, `Xrpl/Client/Json`, `Xrpl/Client/Exceptions`, `Xrpl/Models/Subscriptions`, `Xrpl/Utils` and `Xrpl/Wallet`: moves, stays or is split; public types in its signatures; internal members used by others or by tests, and what replaces them; `TypeForwardedTo` or not.
- [ ] **Step 2:** Write the contract of each overridable member as C# that compiles against stubs. Check by script that no moving type mentions one that stays.
- [ ] **Step 3:** Update the interfaces of tasks 3.2 to 3.5 here. The owner approves before 3.2 starts.

Result: `specs/2026-12-23-xrpl-core-types.md`. Where it differs from what stood here before, its section 7 gives the reason.

### Task 3.2: The boundary, still inside `Xrpl`

**Files:** Create in `Xrpl/Client/`: `LedgerConnection.cs`, `TransportOptions.cs`, `LedgerRequestManager.cs`, `PendingRequest.cs`, `ResponseEnvelope.cs`, `ConnectionStatus.cs`, `Delegates.cs`, `AdminCredentials.cs`, `Exceptions/ConnectionExceptions.cs`; `Xrpl/Wallet/TextWalletKdf.cs`; `Tools/CoreBoundary/core-types.txt` exists and is changed. Modify `connection.cs`, `RequestManager.cs`, `IXrplClient.cs`, `Exceptions/XrplException.cs`, `XrplWallet.cs`, `BaseResponse.cs`, `Tests/PublishedConsumer/Program.cs`.

**Interfaces:** Produces the following, bodies left out, next to the public members that section 3 of the types document moves up and `TransportOptions` with all properties of today's `ConnectionOptions`. Section 4 of that document says what each member may rely on. Every new protected member begins with `Core`:

```csharp
#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xrpl.Client;
using Xrpl.Client.Exceptions;

namespace Xrpl.Core;

public abstract partial class LedgerConnection
{
    // Validates the options and keeps the object, not a copy. Calls no overridable member.
    protected LedgerConnection(string server, TransportOptions options) => throw null!;

    protected TransportOptions CoreOptions => throw null!;
    protected bool CoreHasErrorHandler => throw null!;
    protected bool CoreHasWarningHandler => throw null!;

    protected Task CoreChangeServerAsync(string server, TransportOptions? options, CancellationToken cancellationToken) => throw null!;
    protected Task<object> CoreSendAsync(Func<TransportOptions, PendingRequest> create, RequestFailurePolicy? policyOverride, CancellationToken cancellationToken) => throw null!;
    protected Task CoreRaiseErrorAsync(string? error, string? errorMessage, string? message, object? data) => throw null!;
    protected Task CoreRaiseWarningAsync(string warning, string? message) => throw null!;

    protected abstract LedgerRequestManager CoreRequests { get; }
    protected abstract ConnectionManager CoreWaiters { get; }
    protected abstract ref WebSocketClient? CoreSocket { get; }               // returns the field
    protected abstract ref System.Timers.Timer? CoreAttemptTimer { get; }     // returns the field
    protected abstract Task CoreDispatchStreamAsync(byte[]? frame);
    protected abstract Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame);
    protected abstract string CoreDescribeError(Exception error);
}

public abstract partial class LedgerRequestManager
{
    protected LedgerRequestManager() => throw null!;

    // sessionId is null for a frame that did not come from a socket.
    protected internal (ResponseEnvelope Envelope, bool Handled) CoreHandleFrame(byte[] frame, long? sessionId) => throw null!;
    protected PendingRequest CoreRegister(Guid id, string message, Func<string?>? command, Type resultType, TimeSpan timeout, CancellationToken cancellationToken) => throw null!;
    protected void CoreComplete(Guid id, ResponseEnvelope envelope, byte[]? frame) => throw null!;
    protected static void CoreValidateTimeout(TimeSpan timeout) => throw null!;
    protected static string CoreApplyAdminCredentials(string json, AdminCredentials? credentials) => throw null!;

    protected virtual ResponseEnvelope CoreReadEnvelope(byte[] frame) => ResponseEnvelope.Read(frame);
    protected abstract object? CoreCreateResult(ResponseEnvelope envelope, byte[]? frame, Type resultType);
    protected abstract Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame);
}

// Made by CoreRegister only. Knows its manager, its own entry in the table and the session it was written on.
public sealed class PendingRequest
{
    internal PendingRequest() => throw null!;

    public Guid Id => throw null!;
    public string Message => throw null!;
    public Task<object> Promise => throw null!;
}

// A library that reads envelopes itself fills it with an object initializer.
public readonly struct ResponseEnvelope
{
    public Guid? Id { get; init; }              // null: missing, or not a GUID in a string
    public string? Type { get; init; }
    public string? Status { get; init; }
    public string? Error { get; init; }
    public bool HasError { get; init; }         // error, error_message or error_exception is there
    public bool HasWarnings { get; init; }
    public int ResultOffset { get; init; }      // position in the frame
    public int ResultLength { get; init; }      // 0: no result; a JSON null is there, with length 4
    public object? Document { get; init; }      // the library's own envelope, if it made one

    public static ResponseEnvelope Read(byte[] frame) => throw null!;
}
```

- [ ] **Step 1:** Separate commit, no line changed otherwise: every moving type gets a file of its own, so that 3.3 is `git mv` only.
- [ ] **Step 2:** `Connection : LedgerConnection`. `ConnectionOptions` stays nested, derives from `TransportOptions` and declares nothing. `config` returns `(ConnectionOptions)CoreOptions`; there is no second field. **The public fields `ws`, `timer`, `connectionManager` and `requestManager` stay declared here**: the runtime does not find a field in a base class, and an application compiled against 11.32.1 would fail. The overrides return them. `Base64Encode` and `Base64Decode` stay. `Request` and `GRequest` go through `CoreSendAsync`; `create` gets the options as they are after the wait and takes the credentials and the default timeout from them; it passes the token on and does not throw after `CoreRegister`. The base classes are `partial`: members that existed stay without nullable annotations, new ones stand in a file with `#nullable enable`.
- [ ] **Step 3:** `RequestManager : LedgerRequestManager` keeps its nested types and the signatures that return them. It overrides `CoreReadEnvelope` with the `ErrorResponse` it reads today and passes it on in `Document`. A `PendingRequest` keeps its manager and its own `TaskInfo`, and notes the session it is written on; `CoreHandleFrame` gets the session of the frame. Both are only carried here, 3.5 uses them.
- [ ] **Step 4:** The keep-alive ping becomes a request of the transport itself, marked by `internal bool IsCoreRequest` on `TaskInfo`; the flag, never the result type, keeps it away from `CoreCreateResult`: `internal PendingRequest RegisterCore(string command, JsonObject parameters, TimeSpan timeout, AdminCredentials credentials, CancellationToken cancellationToken)`. The JSON it sends does not change, nor what counts as a good answer: `result` is an object, missing or null; an array or a scalar is a failed ping. The exception filters of the ping stay. Tests: `result: []` reconnects, and an `OnPing` handler that throws each of `OperationCanceledException`, `ObjectDisposedException`, `NotConnectedException` does not. Task 3.5 uses the same method.
- [ ] **Step 5:** `TestURequestManagerCancellation` reads private fields of `RequestManager` by reflection. Give it `internal int PendingCount` and `internal int TimerCount` in the base instead. No other test changes.
- [ ] **Step 6:** Add the checks of section 5 of the types document to `Tests/PublishedConsumer`, with the values the published package gives. Add a project that compiles a subclass of `Connection` which uses `System.Net.Sockets.Socket`.
- [ ] **Step 7:** In `core-types.txt` remove the two lines of split types and add the new ones. `dotnet run Tools/CoreBoundary/CoreBoundary.cs -- <Xrpl.dll> Tools/CoreBoundary/core-types.txt <Xrpl.Tests.dll>` reports no error.
- [ ] **Step 8:** Run every test in `Tests/Xrpl.Tests/Client`, `TestIConnectionStates` and `compatibility`. Expected: PASS. Commit `refactor(client): separate transport from protocol`.

### Task 3.3: The move

**Files:** Create `Xrpl.Core/Xrpl.Core.csproj`; `git mv` the files of the list; create `Xrpl/TypeForwards.cs`.

- [ ] **Step 1:** Move. Only `using`, project files and documentation comments change (`cref` of `RequestTooLargeException` to `ConnectionOptions`). Namespaces stay. Protected members that exist for the two libraries, and the classes `LedgerConnection` and `LedgerRequestManager`, get `[EditorBrowsable(EditorBrowsableState.Never)]`. The project references `Xrpl.Keypairs` and `NBitcoin`, not the codec, and does not set `<Nullable>`: annotations on moved types would be new warnings for users. `Xrpl.Core` joins the solution, and the assemblies `check-published-consumer.sh` requires to be loaded.
- [ ] **Step 2:** `InternalsVisibleTo` for `Xrpl.Tests` and `Xahau.Tests` only.
- [ ] **Step 3:** Run all unit tests, all integration shards and `compatibility`. Expected: PASS, and no suppression file for package validation. If validation reports forwarded types or members that moved to a base class, stop and bring the report to the owner. Commit `refactor: move the transport to Xrpl.Core`.

### Task 3.4: Keys

**Files:** Create `Xrpl.Core/Keys/KeyDerivation.cs`, `DerivedKey.cs`, `LedgerKey.cs`, namespace `Xrpl.Core`. `RFC1751`, `XummExtension` and `TextWalletKdf` came with 3.3; the BIP-39 words are in NBitcoin, which `Xrpl` keeps for `GenerateMnemonic` and its neighbors. Modify `Xrpl/Wallet/XrplWallet.cs`, `XrplSigningKey.cs`. Test `Tests/Xrpl.Tests/Wallet/TestULedgerKey.cs`.

**Interfaces:** Produces:

```csharp
[EditorBrowsable(EditorBrowsableState.Never)]
public static class KeyDerivation { /* one method per source below, each returning DerivedKey(PublicKey, PrivateKey, Seed?, Algorithm).
    Where a seed is generated the algorithm is mandatory: FromEntropy and FromNormalizedText of XrplWallet pass its changeable DEFAULT_ALGORITHM,
    which the core cannot see. Defaults of XrplWallet stay per factory: Generate ed25519, secret numbers secp256k1. No default or optional parameter changes */ }

public sealed class LedgerKey : IDisposable
{
    public static LedgerKey FromSeed(string seed, string? algorithm = null);
    public static LedgerKey FromPrivateKey(string privateKey);
    public static LedgerKey FromKeyPair(string publicKey, string privateKey);      // taken as given
    public static LedgerKey FromEntropy(byte[] entropy, string? algorithm = null);
    public static LedgerKey FromMnemonic(/* parameters of XrplWallet.FromMnemonic without masterAddress */);
    public static LedgerKey FromSecretNumbers(string[] numbers, string algorithm = "secp256k1");
    public static LedgerKey FromSecretString(string secret, string algorithm = "secp256k1");
    public static LedgerKey FromNormalizedText(/* parameters of XrplWallet.FromNormalizedText without masterAddress; the KDF is TextWalletKdf */);
    public static LedgerKey FromExternalSigner(string publicKey, Func<byte[], byte[]> sign);
    public string PublicKey { get; }
    public string DerivedAddress { get; }
    public byte[] Sign(byte[] message);
    public static bool Verify(string publicKey, byte[] message, byte[] signature);
}
```

- [ ] **Step 1:** Tests: every wallet fixture gives the same key and address through both classes; `ToString` and JSON of `LedgerKey` contain no secret, and the JSON of `XrplWallet` is what it was; `Sign` after `Dispose` throws; `new XrplWallet(publicKey, null)` and a pair that does not match behave as before, and only `Key` throws for the first; after `XrplWallet.DEFAULT_ALGORITHM = "secp256k1"`, `FromEntropy` and `FromNormalizedText` of the wallet give such keys, `XrplWallet.Generate()` still gives ed25519, and so do the same factories of `LedgerKey`. The test restores the field.
- [ ] **Step 2:** `XrplWallet` keeps fields, constructors and optional parameters, fills them from `KeyDerivation` and creates `[JsonIgnore] public LedgerKey Key` on first use. `XrplSigningKey` keeps its class and its part that signs transactions.
- [ ] **Step 3:** Run wallet tests and `compatibility`. Expected: PASS. Commit `refactor: move key derivation to Xrpl.Core`.

### Task 3.5: Admission of a session

**Files:** Modify `Xrpl.Core/Client/LedgerConnection.cs`, `ConnectionSession.cs`. Create `SessionAdmission.cs`, `SessionRejectedException.cs`. Test `Tests/Xrpl.Tests/Client/TestUSessionAdmission.cs` with a scripted server.

**Interfaces:** Produces:

```csharp
// default(SessionAdmission) is Retry: a step that decided nothing opens nothing.
public readonly struct SessionAdmission
{
    public static SessionAdmission Accepted => throw null!;
    public static SessionAdmission Retry(string reason) => throw null!;
    public static SessionAdmission Rejected(SessionRejectedException error) => throw null!;
}

// Works until its session ends, also after admission. Never carries admin_user and admin_password.
public interface ISessionRequests
{
    long SessionId { get; }
    Task<JsonElement> SendAsync(string command, JsonObject? parameters, CancellationToken cancellationToken);
}

public abstract partial class LedgerConnection
{
    protected virtual TimeSpan CoreAdmissionTimeout => TimeSpan.FromSeconds(10);
    protected virtual ValueTask<SessionAdmission> CoreAdmitSessionAsync(ISessionRequests session, CancellationToken cancellationToken) => new(SessionAdmission.Accepted);

    // Throws DisconnectedException unless this very session is live and admitted. Task 5.7 needs it.
    protected Task<object> CoreSendAsync(long sessionId, Func<TransportOptions, PendingRequest> create) => throw null!;
}
```

`SessionRejectedException : NotConnectedException`, not sealed, in `Xrpl.Client.Exceptions`, constructor `(string message, Exception? innerException = null)`. `ConnectionStopReason` and `ConnectionWaitOutcome` each get `Rejected` as their **last** member, so the numbers of the others stay.

- [ ] **Step 1:** Tests, each with a scripted server:

| Test | Asserts |
| --- | --- |
| `TestUWaitingRequest_IsSentAfterAdmission` | a `submit` that waited during a reconnect arrives after `server_info` was answered and accepted |
| `TestUNewRequest_DuringAdmission` | a `submit` issued when the socket is open and `server_info` unanswered does not arrive before the answer |
| `TestUSessionChanges_BetweenPreparingAndWriting` | a request prepared on one session is never written to another one |
| `TestUConnect_ReturnsAfterAdmission` | `Connect` and `WaitForConnectionAsync` are not complete while the answer is missing |
| `TestURejected_EndsEverything` | `Connect`, a waiting request and a later one throw the very exception that was given; `WaitForConnectionOutcomeAsync` returns `Rejected`; no further attempt |
| `TestURejected_StatusHandlerChangesServer` | the caller who waited gets the exception, although the handler has switched to a server that is accepted |
| `TestURejected_OnAutomaticReconnect` | the same after a drop; the status stream has the stop reason |
| `TestURetry_CountsAttempts` | a server that never answers is tried as often as the options allow, then `ReconnectExhaustedException` |
| `TestULateAnswerOfAnOldSession` | does not admit the new one |
| `TestUChangeServerAndDisconnect_DuringAdmission` | neither hangs; the later operation wins; `ChangeServer` clears a rejection |
| `TestUStepThatThrowsOrHangs` | an exception, and a step that never completes and ignores its token, both count as `Retry` |
| `TestUStepCompletesLate` | a given-up step that completes during the next one changes nothing, and its `session.SendAsync` throws |
| `TestUAdmissionToken_CallbackBlocksOrThrows` | a callback on the token that calls `ChangeServer` from another thread and waits does not deadlock; one that throws is contained |
| `TestUAdmissionToken_OutlivesAccepted` | after `Accepted` the token is not cancelled and can still be registered on; the end of the session cancels it |
| `TestURejected_NobodyWaits` | a rejection that no caller awaits raises no `UnobservedTaskException` |
| `TestULateFrame_BetweenCreateAndWrite` | a frame of the old socket with a reused id, arriving after `create` and before the write, does not complete the new request |
| `TestURequest_RegisteredAfterServerSwitch` | a request checked on session A and registered after the switch fails with `DisconnectedException`, and server B receives nothing |
| `TestUAdmissionRequests_CarryNoCredentials` | with `AdminUser` and `AdminPassword` set, the whole recorded `server_info` has neither, and nothing else arrives before the answer |
| `TestUDelayedOnConnected_AcrossReconnect` | `OnConnected` of session A returns after an automatic reconnect opened B: no `Connected` status and no ping reach B before it is admitted, with a short `HealthCheckInterval` |
| `TestUReusedId_OverTwoSockets` | the late answer of a retired socket does not complete a request of the new session with the same id |
| `TestUSendFailure_AfterReuseOfId` | a write that fails late does not reject the new request with the same id |
| `TestUCloseDuringAdmission` | admission is settled before `OnDisconnect` is raised |
| `TestUSessionEvents_Order` | the table of section 6, one case for each way a session ends |
| `TestUSessionNeverAdmitted_IsNotAnnounced` | neither `OnConnected` nor `OnSessionEnded` for it |
| `TestUDefault_IsWhatItWas` | with the default method, order of events and release of requests are as recorded before |

- [ ] **Step 2:** Section 6 of the types document is the contract: the places that take an open socket for a connection, the step, the verdict, the ping and the order of events. The state lives on `ConnectionSession`. It is read in `ShouldBeConnected`, `WaitForConnectionAsync` and `Connect`, and under `_transitionLock`, with the identity of the session, where a request is written. The public `IsConnected()` still speaks about the socket. The step runs after the message processor has started and before waiting callers are released; the reconnect loop waits for the verdict before it lets go of its counter. Three points that are easy to get wrong:
  - The token of the step is cancelled only when the session ends or the step is given up, never by `Accepted`, and its source is disposed when the step has returned and the session has ended, not after one of the two.
  - `CoreSendAsync` binds a request to its session right after `create`. `CoreHandleFrame` looks an id up once and completes or rejects exactly the entry it checked (done in 3.2). `create` of both overloads gets the options, read once.
  - The shared signal carries the exception as its result, or its fault is observed, so that a rejection nobody awaits raises no `UnobservedTaskException`.
- [ ] **Step 3:** `CHANGES.md` names the one visible change for XRPL: a request that passed the check on session A and is registered after a server switch has rejected what was pending fails with `DisconnectedException`, instead of being written to session B.
- [ ] **Step 4:** Run the tests of tasks 3.2 and 3.3 again. Expected: PASS. Commit `feat: admit a session before sending anything on it`.

---

# Phase 4. Reading

Phase 4 creates **response** models and what they share. **Request** models, their validation and their integration tests belong to the tasks of phases 5 and 6 that send them. Tests that need data on the stand create it with `XahauStand.SubmitAsync` and `HookFixtures`.

### Task 4.1: Values and options

**Files:** Create `Xahau/Models/Common/XahauAmount.cs`, `XahauIssue.cs`, `XahauPathStep.cs`, `Xahau/Json/XahauJsonOptions.cs`, `XahauRawJson.cs`, converters. Test `TestUXahauValues.cs`.

**Interfaces:** Produces `XahauAmount.Native(long drops)`, `XahauAmount.Issued(string currency, string issuer, string value)`, `bool IsNative`; `XahauIssue.Native`, `XahauIssue.Issued(string currency, string issuer)`; `XahauJsonOptions.Default`; `XahauJsonOptions.CreateStrict(ICollection<string> unknownMembers)`.

- [ ] Tests: the tables of task 1.3 through model, JSON, codec and back. An amount object without an issuer throws; an issue without one is allowed for `XAH` only. Native values may be negative in metadata. `delivered_amount` may be `"unavailable"`.
- [ ] Commit `feat(xahau): values and JSON options`.

### Task 4.2: Transaction framework and hook metadata

**Files:** Create `Xahau/Models/Transactions/XahauTransactionResponse.cs`, `XahauTransactionUnknown.cs`, `XahauTransactionType.cs`, `Xahau/Models/Metadata/*.cs`, `Xahau/Json/TransactionConverter.cs`, `Xahau/Utils/XahauBinary.cs`. Test `TestUUnknownTransactions.cs`, `TestUHookMetadata.cs`.

**Interfaces:** Produces `abstract class XahauTransactionResponse` with the common fields, those of emitted transactions included; `XahauTransactionUnknown { JsonElement? Raw; string? Blob; string? DecodeError; }`; `XahauBinary.ReadTransaction(string blob)`, which never throws for content; `HookExecution { string Result; long ReturnCode; byte[] ReturnData; string? ReturnText; ulong Instructions; ... }`; `HookEmission { string HookHash; string HookAccount; string EmittedTxnId; string? EmitNonce; }`.

- [ ] Tests: an invented type in JSON keeps `Raw`; a blob with type code 999, and one with an unknown field, keep `Blob` and `DecodeError`, and in a ledger in which such a blob comes first the next transaction is read, for JSON and for binary; `HookReturnCode` `8000000000000005` is -5 and `5` is 5; bytes `FF FE` give `ReturnText` null and the bytes; an emission is linked to its transaction.
- [ ] Commit `feat(xahau): transaction framework and hook metadata`.

### Task 4.3: Transaction response models

Two pull requests: **4.3a** the 25 inherited types of section 7: 21 enabled ones, `AccountDelete` and three pseudo-transactions; **4.3b** the 18 new ones. Each type has a file in `Xahau/Models/Transactions/`.

- [ ] Tests: every vector of the types reads in strict mode with no unknown member and writes back to equal normalized JSON.
- [ ] Commit `feat(xahau): inherited transactions` and `feat(xahau): new transactions`.

### Task 4.4: Ledger objects

Two pull requests: **4.4a** models in `Xahau/Models/Ledger/`, inherited and new; **4.4b** `Xahau/Utils/LedgerIds.cs`.

**Interfaces:** Produces `static class LedgerIds`, every method returning 64 hex digits: the inherited ones; `Hook(string account)`, `HookDefinition(string hookHash)`, `HookState(string account, string key, string ns)`, `HookStateDirectory(string account, string ns)`, `EmittedTransaction(string id)`, `EmittedDirectory()`, `UriToken(string issuer, byte[] uri)`, `ImportVlSequence(string publicKey)`, `UnlReport()`, `Random()`, `Cron(uint startTime, string? account)`, `AppLoader(string account)`, `Manifest(string publicKey)`, `ManifestDirectory(...)`.

- [ ] Formulas and the exact inputs come from `Indexes.cpp`; the id of `Cron` is built from parts, not one hash. Tests: strict reading of every entry vector; each function gives the id of a real object; `Cron` with and without an account.
- [ ] Commit `feat(xahau): ledger objects` and `feat(xahau): ledger object ids`.

### Task 4.5: Client and admission

**Files:** Create `Xahau/Client/XahauClient.cs`, `IXahauClient.cs`, `XahauConnection.cs`, `XahauNetwork.cs`, `NetworkMismatchException.cs`, `XahauResponse.cs`, `XahauNodeException.cs`. Test `TestUXahauClient.cs`, `TestIXahauClient.cs`.

**Interfaces:** Produces:

```csharp
public sealed class XahauNetwork
{
    public static XahauNetwork Mainnet { get; }
    public static XahauNetwork Testnet { get; }
    public static XahauNetwork Custom(uint id, bool isTest);
    public uint Id { get; }
    public bool IsTest { get; }
}
public sealed class NetworkMismatchException : SessionRejectedException
{
    public uint Expected { get; }
    public uint? Actual { get; }
    public string? ActualNativeCurrency { get; }
}
public class XahauClient : IXahauClient
{
    public XahauClient(string server, XahauNetwork network, TransportOptions? options = null);
    public Task Connect(CancellationToken cancellationToken = default);
    public Task ChangeServer(string server, CancellationToken cancellationToken = default);
    public Task<XahauResponse<T>> Request<T>(XahauRequest request, CancellationToken cancellationToken = default);
}
```

- [ ] `XahauConnection` is `internal sealed`: the public `WebsocketSendAsync` of its base class would be a way around every check. In `create` it takes the credentials and the default timeout from the options it is given, never from `CoreOptions`, and it hands only its own options type to `CoreChangeServerAsync`.
- [ ] `network_id` is in `result.info`, `native_currency_code` in `result` itself. Same id and `XAH`: accepted. Another value, or an answer without an id: rejected. An error such as `slowDown`, or no answer in 10 seconds: retry. The step uses `session.SendAsync` only. `Custom` throws for ids of 1024 and less.
- [ ] Tests: a client for `Testnet` and a server that says 21337 throws and has sent nothing but `server_info`, recorded whole and without `admin_user` and `admin_password`; the same with the right id and `XRP`; an address in X-format whose test flag contradicts `IsTest` is refused.
- [ ] Commit `feat(xahau): client bound to a network`.

### Task 4.6: RPC methods

**Files:** Create `Xahau/Models/Methods/*.cs`, `.ci-config/xahau-rpc-methods-ignore.txt`. Modify `.ci-config/check-rpc-methods.sh`. Test `TestIXahauRpc*.cs`.

- [ ] The script gets parameters for the source, the SDK directory and the ignore list, and an extractor for `Handler.cpp` that finds both the table and the handlers registered by template. A test of the extractor requires `ledger`, `version` and `hook_validate` in its output.
- [ ] Two pull requests: accounts, transactions, ledger, server; then hooks (`account_namespace`, `hook_validate`, `simulate`, `random`, `pwa_validate`), books and paths. One stand test for each method; `account_namespace` with 300 entries written by the `state` hook, page by page; `simulate` of a payment that the `reject` hook refuses shows the execution and its text.
- [ ] Commit `feat(xahau): RPC methods` and `feat(xahau): RPC methods for hooks and books`.

### Task 4.7: Streams

- [ ] **Files:** `Xahau/Models/Subscriptions/*.cs`, `XahauConnection.cs`. Typed events for `ledger`, `transactions`, `transactions_proposed`, `accounts`, books, `server`, `manifests`, `validations`. Tests: a payment arrives with its hook executions; an unknown transaction type arrives and the stream goes on; after a reconnect `OnConnected` comes only after admission.
- [ ] Commit `feat(xahau): streams`.

### Task 4.8: Explorer example

- [ ] `Examples/Xahau.Explorer/`: reads ledgers `--from`, `--count`, `--step`, `--binary` in strict mode, prints transactions with hook executions and emissions, and ends with counts by type, unknown members and exceptions. Exit code 1 if there are any.
- [ ] Run it for 1,000 consecutive ledgers and for 1,000 over the whole history, with the ledger range and hashes in the report. Attach both. Commit `docs(examples): Xahau explorer`.

---

# Phase 5. Sending

### Task 5.1: Field table and wallet

**Files:** Create `Xahau/Protocol/transactions.json`, `Tools/XahauProtocol/TransactionTable.cs`, `Xahau/Wallet/XahauWallet.cs`, `XahauSignature.cs`, `SigningRules.cs`. Test `TestUTransactionTable.cs`, `TestUXahauWallet.cs`.

**Interfaces:** Produces:

```csharp
public sealed record XahauSignature(string Blob, string Hash);
public sealed class XahauWallet
{
    public XahauWallet(LedgerKey key, XahauNetwork network, string? account = null);
    public XahauSignature Sign(IXahauTransaction transaction);
    public XahauSignature Sign(JsonObject transaction);
    public XahauSignature Sign(IReadOnlyDictionary<string, object> transaction);
    public XahauSignature SignFor(JsonObject transaction);          // one part of a multisignature
    public static XahauSignature Combine(params string[] blobs);
}
internal static void SigningRules.Check(JsonObject transaction, XahauNetwork network);
```

- [ ] `transactions.json` has for each type: category (`signable`, `relayed`, `readable`), required and optional fields, flags, amendment. The tool generates the part that is in `transactions.macro` and `TxFormats.cpp`; rules found in `preflight` are added by hand and marked with file and line. A test compares the generated part with the pinned sources.
- [ ] Tests, through typed, JSON, dictionary, single and multisigning where each applies: no `NetworkID`; 21338 in a wallet for 21337; 12345; a readable type by name and by number; `AccountDelete`; `SetManifest`; `EmitDetails`; `FirstLedgerSequence`; an unknown nested field, with the path in the message. All throw before a signature exists.
- [ ] For each signable type a transaction made in the test with a test key is signed, verified and decoded again. The stand accepts them in the later tasks. Commit `feat(xahau): wallet bound to a network`.

### Task 5.2: Autofill and fee

**Files:** Create `Xahau/Client/Autofill.cs`, `AutofillOptions.cs`, `FeeEstimate.cs`, `FeeLimitExceededException.cs`. Test `TestUFee.cs`, `TestIFee.cs`.

**Interfaces:** Produces `Task<T> Autofill<T>(T transaction, AutofillOptions options, CancellationToken)`; `AutofillOptions.SignedBy(LedgerKey key)`, `AutofillOptions.SignedBy(string publicKey)`, `AutofillOptions.MultisignedBy(int signers)`, each with `ulong? MaxFeeDrops`; `FeeLimitExceededException { ulong RequiredDrops; ulong LimitDrops; }`.

- [ ] The estimate follows 8.1. Placeholder signers have distinct accounts in sorted order, a key of 33 bytes and a signature of 72 bytes. A `NetworkID` that is there and differs is an error. `invalidTransaction` becomes an exception with `error_exception` in its message.
- [ ] Stand tests, in which the filled fee is accepted: a payment; one with a memo of 100 bytes; one to an account with the `reject` hook switched to pass; one multisigner and three; the free `SetRegularKey` with the master key. With one drop less than `base_fee` the node refuses the payment; record the code it gives. Unit: above the limit it throws; `SetHook` with 10,000 bytes of code has a limit of 7 XAH.
- [ ] Commit `feat(xahau): autofill and fees`.

### Task 5.3: Submitting and its checks

**Files:** Create `Xahau/Client/Submit.cs`, `OutgoingCheck.cs`, `SubmitOutcome.cs`, `XahauTransactionFailedException.cs`, `XahauOutcomeUnknownException.cs`. Test `TestUOutgoingCheck.cs`, `TestISubmit.cs`.

**Interfaces:** Produces `Task<XahauSubmitResult> Submit(XahauSignature signature, ...)`, `Submit(IXahauTransaction transaction, XahauWallet wallet, ...)`, `SubmitAndWait(...)`, `SubmitMultisigned(...)`; `enum SubmitOutcome { Succeeded, AppliedPartially, Failed }`; `internal static void OutgoingCheck.Verify(string blobOrJson, XahauNetwork network)`.

- [ ] `OutgoingCheck` decodes what is about to be sent and applies `SigningRules`, whoever signed it. It stands in the one method through which `submit` and `submit_multisigned` leave the client.
- [ ] Unit tests with a server that records what arrives. Paths: `Submit` with a blob, with a transaction, `SubmitAndWait`, `SubmitMultisigned`, `Request` with a request object, `Request` with JSON. Ids: right, missing, 21338, 12345. For every wrong one the call throws **and the server received nothing**.
- [ ] Stand tests: `tesPARTIAL` from clearing a namespace with 300 entries gives `AppliedPartially`, and repeating it ends in `Succeeded`; `tecHOOK_REJECTED` from `SubmitAndWait` carries the execution with its text, from `Submit` only the code. Scripted server: Review Focus 2.
- [ ] Commit `feat(xahau): submission with a last check`.

### Task 5.4: Payments, accounts, DEX

- [ ] Request models, validation and stand tests for `Payment`, `TrustSet`, `AccountSet`, `SetRegularKey`, `SignerListSet`, `DepositPreauth`, `TicketCreate`, `Clawback`, `OfferCreate`, `OfferCancel`, `OracleSet`, `OracleDelete`. Each is submitted once with success, checked for the changed ledger object, and refused once with the expected code. Entries in `coverage.json`, vectors removed from `missing.txt`. This holds for every task that follows.
- [ ] Two pull requests: accounts and payments; DEX and oracles. Commits `feat(xahau): payments and account settings`, `feat(xahau): offers and oracles`.

### Task 5.5: Escrows, checks, channels, claims

**Files:** Request models; `Xahau/Wallet/ChannelClaim.cs`; `Base/Xrpl.BinaryCodec/ProtocolCodec.cs`. Test `TestUChannelClaim.cs`, `TestIEscrow.cs`, `TestIChannels.cs`, `TestIChecks.cs`.

**Interfaces:** Produces `ProtocolCodec.EncodeForSigningClaim(string channelId, string value, string currency, string issuer)`; `ChannelClaim XahauWallet.SignClaim(PaymentChannelEntry channel, XahauAmount amount)`; `static bool XahauWallet.VerifyClaim(PaymentChannelEntry channel, ChannelClaim claim)`.

- [ ] Token preimage: `434C4D00`, channel, 8 bytes of the value, currency, issuer (`PayChan.h`). The XRPL codec throws for it. Expected bytes for XAH, for a whole and for a fractional token value are written out in the test, calculated from the source and confirmed by the stand accepting the claim: a function that checks only itself proves nothing.
- [ ] `SignClaim` and `VerifyClaim` refuse another currency, and the same currency of another issuer. Escrow of a token and `EscrowID` are cases of their own. Locked balances are visible on the trust line.
- [ ] Two pull requests: escrows and checks; channels and claims. Commits `feat(xahau): escrows and checks`, `feat(xahau): payment channels and claims`.

### Task 5.6: `Remit`, `Invoke`, URI tokens

- [ ] **Files:** `Xahau/Models/Transactions/{Remit,Invoke,URIToken*}.cs`, `TestIRemit.cs`, `TestIInvoke.cs`, `TestIUriToken.cs`. `Remit`: several amounts, existing URI tokens, a minted one, `Inform`, creation of the destination. URI tokens: mint, sell, buy in XAH and in a token, cancel, burn. `Invoke` with `HookParameters` and `Blob`, against the `state` hook, whose entry is then read.
- [ ] Commit `feat(xahau): Remit, Invoke and URI tokens`.

### Task 5.7: Refusals in `Xrpl`

**Files:** Create `Xrpl/Client/ForeignNetwork.cs`, `ForeignNetworkException.cs`. Modify `Xrpl/Wallet/XrplWallet.cs`, `Signer.cs`, `CoSigningEngine.cs`, `XrplSigningKey.cs`, `Xrpl/Client/IXrplClient.cs`, `connection.cs`, `Xrpl/Sugar/Autofill.cs`, `Submit.cs`. Test `Tests/Xrpl.Tests/Wallet/TestUForeignNetwork.cs`, `Client/TestUForeignNode.cs`.

**Interfaces:** Produces the public `ForeignNetworkException : XrplException`, whose message names the `Xahau` package; `internal readonly record struct NodeIdentity(uint? NetworkId, string? NativeCurrency)`, held on the session.

- [ ] The identity is read with `ISessionRequests` started in `CoreAdmitSessionAsync`, which returns `Accepted` at once. The reading does not use the token of the step; the end of the session rejects it. `submit` and `submit_multisigned` go out with `CoreSendAsync(sessionId, create)` on the session whose identity was read, with credentials and timeout from the options `create` is given. Test: the node changes between reading and writing, and the new one receives nothing.
- [ ] The identity of the node is read once per session, automatic reconnects included, and only `submit` and `submit_multisigned` wait for it. Everything else is sent as today. `networkID` is updated from it after a reconnect too.
- [ ] The transaction is checked **as it was given**, before `Submit` replaces `NetworkID`.
- [ ] Tests, with a server that records: every row about `Xrpl` in 6.3; `Submit` with a transaction and with a dictionary that say 21337; a signed blob through `SubmitRequest`; `SubmitMulti`; `GRequest`, `AnyRequest` and `Request` with a dictionary; a node with id 5000 that says `XAH`; a reconnect from an XRPL node to one that says `XAH`, with a `submit` waiting. Reading from such a node works and raises `OnWarning` once per session.
- [ ] `CHANGES.md` lists it as breaking, with the migration. Commit `feat!: refuse to sign and submit for Xahau with XRPL codes`.

### Task 5.8: Wallet and bot examples

- [ ] `Examples/Xahau.Wallet`: balance, a transfer of XAH and of a token, history. `Examples/Xahau.Bot`: subscribes, calls the `state` hook with `Invoke`, reads what it wrote. Both run against the stand in CI.
- [ ] Look in `xahau.js` and the testnet's own pages for a documented faucet. If there is one, `XahauFaucet.FundAsync`; if not, the documentation says so. Commit `docs(examples): Xahau wallet and bot`.

---

# Phase 6. Hooks and the rest

### Task 6.1: `SetHook` and helpers

**Files:** Create `Xahau/Hooks/HookMask.cs`, `HookHashes.cs`, `HookOperation.cs`, `HookParameter.cs`, `HookNamespace.cs`, `Xahau/Models/Transactions/SetHook.cs`. Test `TestUHookMask.cs`, `TestUHookHashes.cs`, `TestISetHook.cs`.

**Interfaces:** Produces `HookMask.RunOn(params XahauTransactionType[] types)`, `HookMask.Parse(string hex)`, `bool Triggers(XahauTransactionType type)`; `HookHashes.OfCode(byte[] wasm)`; `HookNamespace.FromBytes(byte[] value)`, `HookNamespace.FromTextSha256(string text)`; `HookOperation.Create/Install/Update/Delete/ClearNamespace/Keep`.

- [ ] Values: `RunOn()` is 64 digits `F` except bit 22, which is 0: `FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFBFFFFF`. `RunOn(Payment)` ends in `BFFFFE`. `RunOn(SetHook)` is all `F`. `Triggers` is the inverse for the 76 types with a code of 0 or more; `Invalid` throws.
- [ ] `HookHashes.OfCode` equals the `HookHash` the stand gives the three test hooks. `HookNamespace.FromTextSha256` is what the hook tools of `xahau.js` use; confirm it in their source, and rename the method if they do something else.
- [ ] Stand tests for all six operations, grants, `HookOnIncoming` with `HookOnOutgoing`, a refused pair of equal masks, a refused mix with `HookOn`, `HookCanEmit`, and that a hook runs for exactly the types in its mask. Commit `feat(xahau): install and manage hooks`.

### Task 6.2: `Import`

**Files:** Create `Xahau/Import/XpopReader.cs`, `Xpop.cs`, `ImportAnalysis.cs`, `Xahau/Models/Transactions/Import.cs`. Modify `Autofill.cs`. Test `TestUXpop.cs`, `TestIImport.cs`.

**Interfaces:** Produces `Xpop XpopReader.Read(string jsonOrHex)` with `InnerTransaction`, `InnerMetadata`, `InnerResult`, `Expires`; `ImportAnalysis ImportAnalysis.For(Xpop xpop, Import outer, XahauNetwork network, AccountRootEntry? account, bool accountIsKnownMissing)` with `IReadOnlyList<string> Problems`, `bool? CreatesAccount`, `ImportedKeys? Keys`, `ulong CreditedDrops`, always 0 for the burned fee.

- [ ] Reading: the 24 proofs of `Import_json.h` as they are, marked expired, and a synthetic one whose inner type is 45 and must be read as `XChainAddClaimAttestation`.
- [ ] Autofill for a missing account without `Issuer`: `Sequence` 0, `Fee` 0.
- [ ] Stand, with proofs from task 2.4: a first import creates the account, which receives the starting bonus and nothing for the burned fee; a **new** outer transaction with the right sequence and the old proof gives `tefPAST_IMPORT_SEQ`; keys of a `SetRegularKey` and a `SignerListSet` are copied; an inner `tec` result copies nothing.
- [ ] XML documentation of `Import` starts with the sentence that burned XRP is not credited. Commit `feat(xahau): Import and XPOP reading`.

### Task 6.3: `SetManifest`

**Files:** Create `Xahau/Client/ManifestRelay.cs`. Test `TestUSetManifest.cs`, `TestISetManifest.cs`.

**Interfaces:** Produces `XahauSignature ManifestRelay.Build(string manifestBase64, XahauNetwork network, ulong baseFeeDrops)`; `Task<XahauSubmitResult> ManifestRelay.SubmitAndWait(IXahauClient client, string manifestBase64, TimeSpan timeout, CancellationToken cancellationToken)`.

- [ ] The base64 is decoded into an object with the Xahau definitions. The fee is counted from the length of that object serialized again. Waiting asks for the hash until it is validated or the time is over, which is an unknown outcome.
- [ ] Tests: bytes equal those of a real `SetManifest` from the vectors; the stand accepts one made with `validator-keys` from a test key whose account was funded first, and refuses it with one more field. Commit `feat(xahau): relay validator manifests`.

### Task 6.4: Rewards, cron, remarks

- [ ] `ClaimReward` with `ClaimCurrency`, and opting out, on the stand, with a hook on the issuer that answers. The form for XAH needs the genesis hooks: run it on the testnet by a manual job and say so in `coverage.json`. `CronSet` with start, delay, repeat and removal, and the `Cron` transaction that follows. `SetRemarks` on an account, a URI token and a trust line, an immutable one included. `AccountSet` with `AppLoader` and `HookStateScale`.
- [ ] Commit `feat(xahau): rewards, cron and remarks`.

### Task 6.5: Coverage closed

**Files:** Create `Tests/Xahau.Tests/TestUCoverage.cs`, `.ci-config/check-xahau-coverage.py`.

- [ ] The unit test fails when an enabled amendment has no entry, an entry has an empty cell, or `applies` is false without a reason. The script runs after the integration tests, reads their TRX and fails when a named test did not run or did not pass. `missing.txt` names only types with a reason. Commit `test(xahau): coverage of enabled amendments`.

---

# Phase 7. Finish

### Task 7.1: Remaining watchers

- [ ] `protocol-watch.yml`: a matrix entry for `xahaud` with the files of section 11 of the spec, baseline the pinned commit, its own issue. `rpc-methods`: a second run of the script from task 4.6. Both get `dry_run` and a replaceable input.
- [ ] Start each by hand, once green and once on a changed copy of one upstream file. `protocol-watch` reports a change and ends green, so what counts there is the report. Links in the pull request. Commit `ci(xahau): watch protocol sources and RPC methods`.

### Task 7.2: Documentation

- [ ] README: a Xahau section with a first transaction and the differences that cost money: the network is required, no credit for burned XRP, claims are valid on both networks, the raw socket is not checked. DocFx for `Xahau` and `Xrpl.Core`. `CLAUDE.md`: structure, stand, watchers, how to move the pin. `CONTRIBUTING.md`: where a new type goes; after a release, raise `PackageValidationBaselineVersion` and switch validation on for `Xrpl.Core` and `Xahau`. Commit `docs: Xahau`.

### Task 7.3: Packages

- [ ] Versions of section 12. `nuget.release.yml` packs `Xrpl.Core` and `Xahau`. `release-dry-run.sh` packs everything into a local feed and restores and runs three applications on `net10.0` and `net11.0`: `Xrpl` alone, `Xahau` alone, both. It checks the dependencies in each `.nuspec`. A fourth application has the new `Xahau` and the last `Xrpl` before the split, and is expected to fail with `CS0433`. No package constraint prevents that pair: NuGet has no "conflicts with", and a dependency of `Xahau` on `Xrpl` is ruled out. The lowest `Xrpl` version is documented; a `buildTransitive` target in `Xrpl.Core` that names it in an error is optional.
- [ ] `CHANGES.md` entry. It says that an application is updated through its package or its `.deps.json`: new DLLs beside an old manifest fail with `FileNotFoundException` for `Xrpl.Core`. The owner creates the trusted publishing policies for `Xahau` and `Xrpl.Core`. Commit `chore(release): packages for Xahau support`.

### Task 7.4: Into `dev`

- [ ] Merge `dev` once more. Remove `feat/xahau` from the triggers of task 0.1 and from the base in task 2.5.
- [ ] Go through the five conditions of section 13 and link the evidence for each in the pull request.
- [ ] A review of the whole branch by a reader who has not worked on it. The owner decides on the merge.
- [ ] After the merge: check the first scheduled run of every watcher, and open an issue for phase 8 that links section 17 of the spec.

---

# Phase 8. Next feature: quoting for Xahau

Not part of this branch. It is here because the owner asked that it is not lost. It starts after task 7.4 with a specification of its own; section 17 of the spec has what is known and what it needs. First steps:

- [ ] Compare the payment engines file by file: `src/xrpld/app/paths` in `xahaud` and `src/libxrpl/tx/paths` in rippled 3.5.0. Sort the differences into "same result", "different rule" and "does not exist there".
- [ ] Decide whether the arithmetic of `Xrpl.Amounts` moves to a shared package, or `Xahau` gets an engine of its own.
- [ ] Specification, review, plan, on the pattern of this feature.
