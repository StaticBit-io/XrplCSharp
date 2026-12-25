# Xahau support: one engine, two protocol libraries

Date: 2026-12-23. Status: **revision 3, reviewed twice, owner decisions included**.
Base: `dev` at 86ecc60a (`Xrpl` 11.32.1.0). Feature branch: `feat/xahau`. Nothing reaches `dev` until the
whole feature is done (section 13).

> **What changed in revision 2.** Three independent readers (GPT-6.3 Astra, Opus, Fable) checked the first
> draft against the sources. What they found and what was confirmed there:
> - burning XRP credits **nothing** on Xahau any more (`ZeroB2M` is enabled). The draft presented it as a
>   working path, which would have cost people money (8.4);
> - "check the network after connecting" left a window in which a waiting `submit` goes out first (6.2);
> - accepting mainnet and testnet by default would let a test application spend real funds (6.1);
> - `XrplWallet` signed for Xahau without any check (6.3);
> - the issuer of an issued `XRP` is lost in our JSON converter, above the codec (5.3);
> - `SetManifest`, a first `Import`, token channel claims and `tesPARTIAL` do not fit the ordinary path (8);
> - `AccountDelete` is not enabled; `EmitDetails` and `FirstLedgerSequence` cannot be sent (7);
> - the split of `Connection`, as described, did not compile (5.1);
> - the test node came five phases after it was first needed (13).

>
> **What changed in revision 3.** The same three models, as new readers, checked the plan and found gaps here too.
> - Admission is a state of the session, checked when a request is written, not a moment in the connect sequence (6.2).
> - `RawJson` and `BaseResponse` stay in `Xrpl`: they promise XRPL converters and cannot keep that promise from a core
>   that does not know them (5.1, 5.3).
> - The stand starts from a prepared ledger. Started the usual way, it disables its only funded account in the first
>   ledger (10).
> - Objects returned from the Xahau definitions could be changed by a caller and alter later signatures (4.1).
> - Comparing with the node's JSON needs rules, among them for `UInt64` (4.4).
> - The owner decided the three open questions (16). Quoting for Xahau is planned as the next feature (17).

## 1. Why

The SDK's users build wallets, explorers and bots. They want the same for Xahau, a separate network
(id 21337, testnet 21338) that runs `xahaud`, a fork of rippled with Hooks. No maintained .NET library
for it was found, and nothing is on NuGet.

An application must be able to use both networks in one process without mixing them up.

### Goals

1. Read everything on Xahau: transactions, ledger objects, metadata, streams.
2. Sign and submit every transaction a user can send there today.
3. Work with Hooks: install them, call them, pay their fees, read what they did.
4. Keep the public API and the serialized bytes of `Xrpl` for existing users. The deliberate exceptions
   are the refusals in 6.3 and the text of one kind of currency in 4.3.
5. Notice protocol changes in `xahaud` the way the repository notices them in rippled.

### Non-goals

- Compiling or running hooks. The SDK takes finished WebAssembly bytes.
- Building an XPOP, the proof an `Import` carries: it needs validations collected over time.
- Helping anybody burn XRP for XAH (8.4).
- Creating or signing validator manifests. The SDK relays one that `validator-keys` made.
- Quoting and path finding (`Xrpl.Amounts`), which was verified only against rippled 3.5.0. It is the next feature:
  section 17.
- Sending types whose amendment is not enabled on Xahau mainnet, AMM among them.
- One interface over both networks. An application that wants one defines it itself.

### What would make this a failure even if it works

- A transaction signed for one network with the codes of the other, or an amount that changes meaning.
- An XRPL user who has to change code, or gets Xahau types in autocompletion.
- Two copies of the reconnection logic.

## 2. Facts this design rests on

**Sources.** `xahaud` at 22678ca, which is the release tag `2026.12.7-release+4453` that mainnet runs, and
`server_definitions` from `xahau.network` on 2026-12-23. The repository records them in
`Xahau/Protocol/source.json`: tag, commit, binary SHA-256, hash of the definitions, enabled amendments,
ledger index. Where sources disagree, the release tag decides. `dev` is only watched.

| Compared by name and number | Same | Only on Xahau | Different number |
| --- | --- | --- | --- |
| Fields (350 on Xahau) | 275 | 63 | 12 |
| Transaction types (77) | 36 | 18 | 23 |
| Ledger entry types (38) | 26 | 11 | 1 |
| Result codes (201) | 145 | 25 | 31 |

- **The same number means different things.** Type 45 is `URITokenMint` there and
  `XChainAddClaimAttestation` here. `OracleSet` is 60 there and 51 here; 51 there is `XChainCommit`.
- **Some fields changed type.** `HookOn` is `Hash256` there and `UInt64` here.
- **The native currency code is part of the format.** The zero currency is written `XAH`; the node also
  reads an empty string as native. `XRP` is an ordinary code that somebody can issue.
- **Hash prefixes agree**, and so do keys, addresses and ledger header bytes. Equal prefixes do not mean
  equal content: a payment channel claim in tokens is laid out differently (8.5).
- **`NetworkID` is mandatory** when the node's id is above 1024 and forbidden otherwise, in both servers. A
  number above 1024 therefore does not identify Xahau: XRPL sidechains have them too.
- The definitions file marks the end-of-object and end-of-array fields as not serialized, although they
  are written. It also lists service entries that never appear in a binary: `Generic`, `Invalid`, `hash`,
  `index`, `Transaction`, `LedgerEntry`, `Validation`, `Metadata`.

Where the code is tied to one network today:

- `Field`, `TransactionType`, `LedgerEntryType` and `EngineResult` keep process-wide tables that public code
  can change. A `Field` adds itself in its constructor and replaces an entry with the same code.
- `Field.ObjectEndMarker` and `Field.ArrayEndMarker` are compared by reference.
- `XrplBinaryCodec` has only static methods and is called from 15 files in `Xrpl`, most of them signing.
- `Connection` takes its settings in a nested class, raises events with XRPL models and parses envelopes
  with `XrplJsonOptions.Default`.
- `XrplClient` fills `NetworkID` in two `Submit` overloads only. `Autofill`, `SubmitAndWait` and
  `XrplWallet` know nothing about it.

## 3. Structure

```text
   Xrpl                         Xahau
   client, models, signing      client, models, signing
        \                        /
             Xrpl.Core                 transport, requests, JSON base, keys
                 |
   Xrpl.BinaryCodec   Xrpl.Keypairs   Xrpl.AddressCodec
```

`Xrpl` and `Xahau` do not reference each other. A test asserts it on the built assemblies.

**Mechanism is shared, protocol is not.** A type goes to `Xrpl.Core` only if nothing in it depends on the
network, its signatures included.

| `Xrpl.Core` | `Xrpl` and `Xahau`, each its own |
| --- | --- |
| socket, reconnection, sessions, request matching | client class, RPC methods, typed stream events |
| parsing of the response envelope, connection exceptions | response classes, node errors, result classification |
| | JSON options, raw JSON, **amounts, currencies, issues** |
| key derivation, mnemonics, raw signatures | wallet: account, network, preimage |
| hex, time, string helpers | transactions, ledger objects, flags, result codes |

Amounts are not shared because their JSON form decides what is native. `Payment` exists twice for the same
kind of reason: `HookParameters` there; MPT, `CredentialIDs` and `DomainID` here.

## 4. Codec

### 4.1 `ProtocolDefinitions`

A sealed class in `Xrpl.BinaryCodec`: native currency code, fields by name and by code, transaction types,
ledger entry types, result codes, and the rules that no definitions file contains: which `UInt64` fields are
decimal, whether `PermissionValue` has names.

- **`ProtocolDefinitions.Xrpl`** wraps the existing static tables, the same objects, so public statics such
  as `Field.Flags` keep comparing equal. It stays as changeable as those tables are today; that is existing
  public behavior and is documented, not promised away.
- **`ProtocolDefinitions.Parse(json, rules)`** builds a set that is immutable and shares no field, type or
  code object with the static tables. Creation goes through a path that does not register anything.
  - The native code comes from `rules`. If the file has `native_currency_code`, the two must agree.
  - The end markers are created by the parser, serialized, whatever the file says.
  - A field from this set is frozen: its setters throw, and the codec computes headers from the code instead of reading
    the public array. A test changes everything it can reach and compares the bytes of both networks.
  - Service entries listed in section 2 are kept for lookup by name and cannot be written. Any other
    unknown type, a duplicate name or a duplicate code is an error.
- `Xahau` embeds `definitions.json` and parses it once. It needs no generated C#.

**Initialization.** `ProtocolDefinitions.Xrpl` is lazy and first completes the initializers of the four
static types. None of them refers back to it. Tests in separate processes make each of these the first
touch: the XRPL set, the Xahau set, `Field.Flags`, `Decode`, and several threads at once.

### 4.2 `ProtocolCodec`

An instance class over one set: `Decode`, `Encode`, `EncodeForSigning`, `EncodeForMultiSigning`,
`EncodeForSigningClaim`. `XrplBinaryCodec` keeps its declaration and every member and passes calls to the
XRPL instance. Batch, counterparty and sponsor preimages stay there.

`Encode` for signing is strict: a field that the definitions do not know is an error at every level.

### 4.3 How definitions travel

As an explicit argument, never through a static or an `AsyncLocal`. **Inside the codec the argument is
mandatory.** Overloads without it exist only as public facades that mean XRPL, and a test over the
assembly's IL fails if internal code calls one. Otherwise a forgotten call would silently encode as XRPL.

Places that lose or hard-code the context today, each a checklist item for phase 1:

- `BinaryParser.ReadField`; nested parsers created in `Amount.FromParser` and `XChainBridgeType`;
- the end marker comparisons in `StObject` and `StArray`, which become comparisons by code;
- `StObject.EnsureDispatch`, bound to the static type tables, and the `FromJson` delegate, which carries no
  context;
- `Currency.FromString`, its implicit conversion and its text form; `Amount.FromJson` (`== "XRP"`);
  defaults in `Amount` and `Issue`; `CurrencyType`; `PathSet`;
- `StObject.SetFlag`, the conversion from string to `Field`, `ShaMap`, `DelegatablePermissions`.

`StObject` checks the name of a field as well as its code, for reading, writing and `Has`. `Field.AMMID` of XRPL has the
code that `ObjectID` has on Xahau; asking a Xahau object for it throws instead of returning the other field.

A currency whose 20 bytes hold the native code in the ISO position, but are not zero, is written as hex,
as the servers do. Today's codec prints it as the plain code, and encoding that again makes it native. This is a fix for
XRPL too, and the one place where its decoded text changes. The bytes do not.

### 4.4 Proof

- Existing codec tests pass unchanged. The bytes of all XRPL fixtures are recorded before the change and
  compared after it.
- The static tables are identical before and after the Xahau set is loaded.
- Real Xahau transactions decode, encode back to the same bytes and hash to the ledger's id. The JSON is
  compared with the node's after two steps: members that are not in the definitions are removed by a fixed list
  (`hash`, `date`, `ledger_index`, `ledger_hash`, `close_time_iso`, `inLedger`, `validated`, `ctid`, `meta`, `metaData`,
  `DeliverMax`, `delivered_amount`), and hexadecimal `UInt64` values are compared as numbers, because the node leaves out
  leading zeros and the codec does not. The `value` of an issued amount (an object of `currency`, `issuer` and `value`)
  is compared as an exact number, because both servers write it in scientific form when the exponent is not 0 and lies
  outside -25 to -5 (`STAmount.cpp`), and the codec writes plain decimals on both networks; the number and the bytes are
  the same. A ledger object from `ledger_entry` also has `index`, its key and no part of it: the test checks that it is
  the index asked for and removes it. The node's JSON, so prepared, also encodes to the same bytes. Metadata and ledger
  objects have vector sets of their own.
- Each vector records where it came from. Types absent from mainnet get theirs from the testnet or the stand.
- Both networks encode in parallel threads and get the bytes they get alone.
- An issued `XRP` on Xahau and an issued `XAH` on XRPL keep their issuer in every place an amount can stand.

## 5. `Xrpl.Core`

### 5.1 Transport

`Connection` nests its settings and `RequestManager` nests its result types, so a base class in another assembly can use
neither. Public types therefore stay in `Xrpl` unless the transport itself needs them. The boundary:

- `TransportOptions` in the core holds the settings. `Connection.ConnectionOptions` stays nested, derives from it and
  declares nothing itself; its properties are inherited. The public `ChangeServer` with `ConnectionOptions` stays on `Connection`.
- `LedgerConnection` in the core is the transport. It owns the sessions, the reconnection and the events that carry
  no model. The public fields of `Connection`, the socket and the connection manager among them, stay declared there, because a
  compiled application does not find a field in a base class. What the transport cannot know it asks for through overridable
  members: those fields, the request table, the dispatch of a stream frame, the text of an
  error, and the exception for an error the node returned.
- `LedgerRequestManager` in the core matches requests and responses on a neutral `ResponseEnvelope`: id, type, status, error,
  warnings and the position of the result in the frame.
- `Connection`, `RequestManager` with `XrplRequest` and `XrplGRequest`, `BaseResponse`, `XrplResponse<T>`, `RawJson`,
  `RippledException`, `TransactionFailedException` and the error classifier stay in `Xrpl`, on top of these.
- `Xahau` has its own thin classes for the same roles.

The work starts with a list of every type and member that moves or becomes overridable, approved before code is touched.
Then come, as separate commits, preparing the boundary inside `Xrpl`, moving, and only later the new behavior of 6.2.

### 5.2 Compatibility

- Moved types keep their namespaces and are forwarded with `TypeForwardedTo`.
- What `Xrpl` and `Xahau` use of the core is **public API under semantic versioning**. There is no
  `InternalsVisibleTo` to them: NuGet may pair either with a newer core, and an internal change would then
  fail at run time in the user's application. Infrastructure members are hidden from the editor instead.
- CI validates `Xrpl`, `Xrpl.BinaryCodec` and `Xrpl.Keypairs` against their last published versions, and runs an
  application compiled against the published `Xrpl` with the new assemblies.

### 5.3 JSON

- The core parses only the envelope and has no serializer options.
- `Xrpl` keeps `XrplJsonOptions.Default` and `RawJson` as they are. `Xahau` has `XahauJsonOptions.Default` and its own raw type.
- `Xahau` has its own amount type. A value is native when it is a string of drops. An amount object always has an
  issuer, whatever its currency code. An issue or a path step may name the native currency without one. Contradictory
  combinations are errors in amounts and issues always, and in path steps when they are created. Reading a path step
  takes any combination of valid members, because a ledger can hold one that no payment can take.

### 5.4 Keys

`LedgerKey` in the core: algorithm, public key, and either a private key or an external signer; created from a seed, entropy,
private key, mnemonic, secret numbers, text, or a pair whose keys belong together; signs and verifies raw bytes; gives the address
derived from the key. It erases its private key when disposed.
Only `XrplWallet` makes one from a pair that does not match, through a factory of its own.

Derivation itself is a separate static class that returns seed and key pair, because `XrplWallet` has public fields to fill.
`LedgerKey` shows no secret.

It does not say which account it controls. A key can be the regular key of another account, and of different accounts on
the two networks. That belongs to the wallet. `XrplWallet` keeps its API, fields and constructors, including a pair that does
not match and a missing private key. Its new `Key` is created on first use and is not serialized.

## 6. Keeping the networks apart

### 6.1 The expected network is one value

`XahauNetwork` is `Mainnet` (21337), `Testnet` (21338) or `Custom(id, isTest)`. The client and the wallet require it.
There is no default and no "either of the two": a test application pointed at mainnet by mistake must stop.

### 6.2 A session is admitted before anything is sent

An open socket is not enough to send on. Every session has a state, "admitted" or not, set by a step that runs for each new
session, automatic reconnects and server changes included. The step may send requests of its own on that session.

The state is checked where a waiting caller is released, where `Connect` returns, and once more, under the transition lock
and together with the identity of the session, at the moment a request is written. The last check is the one that matters:
a new request does not wait for anything today if the socket is open.

- `XahauClient` requires the expected `network_id`; a missing or different one is refused. A `native_currency_code` that
  is there has to be the text `XAH`. If it is missing, the node is accepted for `Mainnet` and `Testnet`, whose ids are
  registered to Xahau, and refused for `Custom`, whose id a private `rippled` can have too. The public gateway of the main
  network (`xahau.network`, seen on 2026-12-24) leaves the member out.
- An answer without `info` is no answer to `server_info` and fails that attempt.
- No answer in time, or an error instead of an answer, fails that attempt, and reconnection continues with the attempts
  counted. A wrong answer is final: a new
  `ConnectionStopReason`, no reconnection, and `NetworkMismatchException` for `Connect`, `ChangeServer`, every
  waiting request and every later one.
- An answer that belongs to an earlier session is ignored.
- A message the node sends before it is admitted, other than its answer to the step, is dropped. It raises no event and is not kept.
  The reason text of a close frame is no message: `OnDisconnect` and the status carry it before the admission too.
- After a close that the application did not ask for the client reconnects, also after code 1000 and also during the
  admission, with the same delays and limits. Only 1002, 1003, 1007 and 1010 end it.
- `Connection` in `Xrpl` admits every session, which is today's behavior.

### 6.3 Signing and submitting

| Path | Rule |
| --- | --- |
| `XahauWallet`, typed or dictionary, single or multisigning | `NetworkID` equals the wallet's network. A missing one is an error. The type is on the list of sendable types. Unknown fields are errors |
| `XahauClient` autofill | fills a missing `NetworkID`; a different one is an error, never replaced |
| `XahauClient` submit, signed blob included | decoded and checked again against the client's network. One signature or several, not both, and each verifies; `SetManifest` is the exception |
| `XahauClient` `fee`, `simulate` | the transaction is decoded, and a `NetworkID` of another network is refused. With a signature it has to be there |
| `XrplWallet`, all signing methods | refuses 21337 and 21338 |
| `XrplClient` autofill, submit, multisigned submit, signed blob | refuses 21337 and 21338, or a node whose native currency is `XAH`. The transaction is checked as it was given, before `Submit` replaces its `NetworkID`. What the node is, is read for every session |
| `XrplClient` reading | works. Binary answers decoded by it would be wrong, so a warning is raised once per session |
| Raw `Request` with a dictionary | applies the same rule to `submit` and `submit_multisigned` |
| Raw or typed request to `XahauClient` | commands are `[a-z0-9_]+`. `sign`, `sign_for`, `channel_authorize`, `wallet_propose`, `validation_create` members that hold a secret and family seeds in any text, at any depth, are refused |
| The socket itself | not protected, and documented so |

If a session is refused while `SubmitAndWait` is waiting, the outcome of a transaction already sent is unknown. It is reported
that way, with its record, and the network mismatch as the inner exception.

**What is filled in, checked, recorded and sent is one signed transaction** (8.2). Every method that submits gives it to the
step of the caller before anything is sent, those that sign in the call included.

`IXahauTransaction` and the XRPL `ITransactionRequest` are unrelated, so typed code does not even compile.
Every row has a test.

**What remains.** Two networks that share an id cannot be told apart by it. A payment channel claim contains no
network id, and the same accounts and sequence give the same channel id on both networks, so a claim signed for
one is valid on the other. `XahauWallet` signs a claim only for a channel object, and the documentation says to
use different keys for channels on the two networks.

## 7. Transactions

"Enabled" means enabled in `source.json`. The lists are generated from it and from `transactions.macro`.

- **New, sent by users (13):** `SetHook`, `Invoke`, `Remit`, `Import`, `ClaimReward`, `CronSet`, `SetRemarks`,
  `SetManifest`, `URITokenMint`, `URITokenBurn`, `URITokenBuy`, `URITokenCreateSellOffer`,
  `URITokenCancelSellOffer`.
- **Inherited and enabled (21):** `Payment`, `AccountSet`, `SetRegularKey`, `SignerListSet`, `TrustSet`,
  `DepositPreauth`, `TicketCreate`, `Clawback`, `OfferCreate`, `OfferCancel`, `EscrowCreate`, `EscrowFinish`,
  `EscrowCancel`, `PaymentChannelCreate`, `PaymentChannelFund`, `PaymentChannelClaim`, `CheckCreate`,
  `CheckCash`, `CheckCancel`, `OracleSet`, `OracleDelete`.
- **Read only:** `Cron`, `EmitFailure`, `Entropy`, `GenesisMint`, `UNLReport`, `EnableAmendment`, `SetFee`,
  `UNLModify`, and `AccountDelete`, whose amendment is vetoed.
- **`SetManifest` is relayed, not signed** (8.6). The wallet and `Autofill` refuse it.
- **Anything else** is read as an unknown transaction that keeps its raw JSON, or its blob when it cannot be
  decoded. It is never an exception. It cannot be signed.

`HookParameters` is the only new common field a user can send. `EmitDetails` and `FirstLedgerSequence` appear on
emitted transactions, which the node rejects from outside; `HookName`, `Time` and `JsonTxDelta` wait for their
amendments. All five are read.

Members, flags and rules come from `transactions.macro`, `TxFormats.cpp` for common fields, `TxFlags.h` and each transactor's
`preflight`, not from our XRPL model of the same name. They are kept as one machine-readable table that models, the checks of
dictionaries and the tests all use.

**Coverage is counted by feature, not by type.** A table in the test project lists, for every enabled amendment:
the fields and flags it adds, the operation, one test that succeeds and one that the node refuses. It is read by a test that also
checks that the named tests ran. It includes
token escrows and channels, `ClaimCurrency`, `AppLoader` in `AccountSet`, the forms of `Remit`, remarks, the
incoming and outgoing hook masks, and locked balances.

**Amounts of XAH** are made from drops (`XahauAmount.Native`) or from XAH as `decimal` (`XahauAmount.Xah`, back with
`TryGetXah`). A negative number, one above 100 billion and one with more than 6 decimal places are refused. Nothing is rounded.

## 8. Sending

### 8.1 Fee

1. `Autofill` fills everything else first. The fee is the last step; nothing changes after it.
   `LastLedgerSequence` is 20 ledgers after the open one, as in `Xrpl`.
2. The caller says how the transaction will be signed: with which key, or by how many signers. One multisigner costs more
   than a single signature, and some transactions are free only with the master key.
   The estimate is a complete transaction: `Fee` is `"0"`, `SigningPubKey` is the real one, or empty for
   multisigning, together with one placeholder in `Signers` per expected signer. The node counts them.
3. `fee` is called with that blob. `drops.open_ledger_fee` is the result; it includes hooks and escalation.
   `fee_hooks_feeunits` is only the base part. The node's own load is not in it: such a node refuses with
   `telINSUF_FEE_P`, which is not final, because the node keeps the transaction and tries it again. There is no extra request
   for the load; submitting reports the refusal with advice (same transaction, or same `Sequence` and a higher `Fee`).
4. It covers the sender's hooks and those of parties that can reject the transaction. Parties that merely get
   notified pay for themselves.
5. Above the limit the call fails and names both numbers. It does not cut the fee, as `Xrpl` does: a cut fee is a
   transaction that cannot succeed. The default limit is 2 XAH. For `SetHook` with code it is 2 XAH plus 500 drops
   per byte of code, which is what creation costs.
6. `invalidTransaction` from `fee` is reported with the node's explanation.

### 8.2 Results

`Submit`, `SubmitAndWait` and multisigning follow `Xrpl`, including how an unknown outcome is reported, with these
differences.

- **`XahauSubmitOptions` is a required argument**, because it begins with what becomes of the record. `RecordWith(store)` gives
  the caller the complete `XahauPendingTransaction`, with the signed bytes, and nothing is sent before the task of the step has
  ended. If the step throws or the caller cancels in it, nothing is sent. If it takes longer than the last ledger, the
  transaction is sent all the same and ends as expired, with the usual proof from the ledger before the step on.
  `WithoutRecord` says that a crash leaves nothing to go on with. The options also have `FailHard`, `MaxFeeDrops` and
  `LastLedgerDistance`; the last two are refused with a transaction that is signed already or brings the field.
- **`LastLedgerDistance`** is 20 ledgers by default and from 4 to 200. The queue of the node needs two ledgers more than the one
  in which the transaction arrives (`minimumLastLedgerBuffer`). A node need not keep more than 256 ledgers, and without all of
  them "expired" cannot be proved.
- **One base type, `XahauSubmittedException`,** for the three endings after which something may have reached the network: failed,
  expired, unknown. Any other exception says that the call submitted nothing. So one guard covers everything after the
  request, the wait included: an error that nobody expects, such as `OutOfMemoryException`, becomes an unknown outcome. A cancellation after the submission may have
  begun is an unknown outcome and no `OperationCanceledException`, so that a handler for cancellations cannot swallow it.
- **"Failed" and "expired" need a proof**, because a caller who believes them pays again. Everything else is unknown, with a
  record to look again.
  - *Failed*: a `tec` in a validated ledger. Without a ledger only a `tem` of a type that never looks at the ledger for one, and
    without a field that waits for an amendment. `tem` is not final in general: the node keeps such a transaction too. A
    refusal with `fail_hard` is not final, because a copy sent before can still be applied; it normally ends as expired.
  - *Expired*: every ledger from the one before the submission, whose hash is recorded, to `LastLedgerSequence` says through
    `transaction_entry` that it does not have the transaction. Last, the account is asked whether the `Sequence` is used, in a
    ledger as new as any that was seen. If it is, another transaction took it, and the exception says that a replacement may
    have paid already, and as of which ledger. With a ticket "expired" needs the ticket to be there still.
  - A transaction ordered by `Time`, with the `Sequence` 0, is not submitted: no number protects it.
  - The record has the network, and another network is refused.
- **`tesPARTIAL`** means applied and to be sent again: removing a large hook namespace takes several
  transactions. It is a third outcome, neither success nor failure.
- **`tecHOOK_REJECTED`** carries all hook executions, but only when metadata is there, that is after
  `SubmitAndWait` or `simulate`. A plain `Submit` has the code only.

### 8.3 `SetHook` and hook helpers

- **Masks.** Bit N stands for transaction type N. A **zero** bit means "runs"; bit 22, `SetHook`, is the
  other way round. The builder takes the types that should trigger the hook. `HookCanEmit` uses the same encoding.
  `HookOnIncoming` and `HookOnOutgoing` come as a pair, replace `HookOn` and must differ.
- **Operations** are separate methods: create from code, install by hash, update, delete, clear a namespace, leave
  a position untouched.
- **Hashes.** The hook hash is SHA-512Half of the code **without** the `WSM` prefix. The ledger ids of the
  definition, the state entry and the state directory are other values with functions of their own. A namespace is
  32 bytes; making one from text is an explicit call that names its hashing convention.
- `hook_validate`, a public method, checks code before it is sent.

### 8.4 `Import`

- **No XAH for burned XRP.** `ZeroB2M` is enabled on mainnet and testnet: the credit is zero. `Import` still
  creates an account with a small starting bonus and copies signing keys. The documentation opens with this, and the
  SDK offers no helper that burns anything.
- **First import.** The account does not exist, so `Autofill` cannot ask for its sequence. Without an `Issuer`,
  `Sequence` and `Fee` are 0.
- `XpopReader` decodes the inner transaction and metadata with **XRPL** definitions, because that is what they are.
  It checks what the node checks: `OperationLimit` equals the network id, no `NetworkID`, no ticket, the same account.
  What the import would do depends on the outer transaction and on the account, so that is a second call that takes both, and it
  says "unknown" when something is missing. Neither claims that the proof is genuine.

### 8.5 Payment channel claims

The preimage for XAH has the drops. The preimage for a token has eight bytes of value, the currency and the issuer.
Both are created and verified, with vectors from the node.

### 8.6 `SetManifest`

The node accepts exactly one form, so it does not go through `Autofill` or the wallet: `Sequence` 0, empty key and
signature, the account from the manifest's master key, no other field, and a fee of
`base fee x (100 + 10 x manifest bytes)`. A builder makes it from a finished manifest. Waiting for the result relies
on the transaction id, since there is no `LastLedgerSequence`. The options of a submission hold here too, except
`LastLedgerDistance`, which is refused; `MaxFeeDrops` can only refuse the fee, not lower it.

## 9. Reading

- **Ledger objects:** the inherited ones plus `Hook`, `HookDefinition`, `HookState`, `EmittedTxn`, `URIToken`,
  `ImportVLSequence`, `UNLReport`, `Cron`, `Random`, `Manifest`, `AppLoader`. New fields on `AccountRoot`, trust lines
  and, for remarks, every object. Ids are computed locally and checked against the node.
- **Hook metadata.** `HookExecutions` has the result, code and return string of each hook. The code is a sign bit and
  a magnitude, not two's complement. The string is arbitrary bytes: they are kept, with text when they are valid UTF-8.
  `HookEmissions` links to the transactions that hooks sent.
- **RPC.** Every method of the handler table is implemented or listed with a reason. Implemented beyond the usual ones:
  `account_namespace`, `hook_validate`, `simulate`, `random`, `server_definitions`, `pwa_validate`, `fee` with `tx_blob`, new
  `ledger_entry` selectors. Not implemented: `catalogue_*`, `pwa_info`, `pwa_list`, `unl_list` and other admin methods.
- **Streams:** the same set, with Xahau models. Proposed transactions have an event and a class of their own, so that none is
  taken for a final one. The client does not subscribe again after a reconnect; `IXahauClient` says how to fill the gap.
  `url` subscriptions and the experimental `account_history_tx_stream` have no model.
- **X-addresses** say "test" or "not test", not which network. A flag that contradicts the client's network is an error.
- A **faucet helper** for the public test network: `XahauFaucet.FundAsync`.

## 10. CI and stand

- Pull requests into `feat/xahau` run everything, integration shards included. Those into `dev` leave integration to the
  merge queue, which the feature branch does not have.
- **Stand:** standalone `xahaud` in Docker from the release binary with a checked SHA-256, id 21337, on ports of its own. It starts
  from a prepared ledger file, as `xahaud` itself does for local use (`cfg/genesis.json`): the well-known account holds the
  funds, and the amendments are those of `source.json`. Started from nothing, a node with this id activates `XahauGenesis` in
  its first ledger, which burns the funds and disables the account.
- The genesis hooks for rewards and governance are therefore absent. The tests install what they need.
- The stand has hooks ready that accept, reject and write state, and XPOPs made for it by a test tool with its own publisher
  key. The ones in `xahaud`'s tests expired in 2024.
- Its tests are a separate project and a separate job, `integration-xahau`, that the required `integration` job depends on. A run
  fails when the number of tests that ran is not the expected one, fewer or more, or when one was skipped or inconclusive
  without a listed reason.

## 11. Watchers

| Watch | Compares |
| --- | --- |
| release | the pin with the newest `xahaud` release; opens a pull request |
| definitions | all sections of `server_definitions`, on the stand and on `xahau.network` |
| amendments | enabled ones with `source.json`, by id |
| protocol | macros, flags, formats, `Indexes.cpp`, and the sources of the rules in section 8: fees, masks, `Import`, `SetManifest`, `SetHook`, channel claims |
| RPC methods | the handler table in `Handler.cpp` with the SDK and the list of exceptions |

They are jobs in the existing workflow files and reuse the scripts, with an extractor for each server where the source
differs. GitHub runs schedules only from the default branch. So before the merge each watcher is started by hand on
`feat/xahau`, once on real input and once on input altered to make it fail. The first scheduled run after the merge is
checked.

## 12. Packages

| Package | Version | Why |
| --- | --- | --- |
| `Xrpl.Core`, `Xahau` | 1.0.0 | new |
| `Xrpl.BinaryCodec` | minor | definitions as a parameter; stays `netstandard2.0` |
| `Xrpl` | minor | depends on the core; refusals of 6.3 are listed as a breaking change |
| `Xrpl.X402`, `Xrpl.X402.AspNetCore` | patch | so their users get a tested set |
| `Xrpl.Keypairs`, `Xrpl.AddressCodec` | only if they change | |

- `Xrpl.Core` and `Xahau` target `net10.0` and `net11.0`.
- `nuget.release.yml` packs both and is tried against a local feed: restore `Xrpl`, `Xahau` and both together on each
  target. Trusted publishing for the new ids is set up on nuget.org by the owner before the release.
- README, DocFx, `CLAUDE.md`, and an example each for an explorer, a wallet and a bot.

## 13. How it gets built

Every pull request goes into `feat/xahau`. `dev` is merged into it weekly and before each phase.

| | Phase | Done when |
| --- | --- | --- |
| 0 | CI for the branch, package validation, recorded XRPL bytes | a pull request runs everything |
| 1 | Codec with definitions as a parameter | recorded bytes identical |
| 2 | `Xahau` project with definitions and `source.json`; stand and shard; definitions, amendments and release watch | real transactions round-trip |
| 3 | `Xrpl.Core`: list of types, envelope and JSON, transport, keys; then admission of sessions | old application runs on new assemblies |
| 4 | Reading: models, client, RPC, streams | explorer example |
| 5 | Network rules, fee, signing, submitting; inherited types, `Remit`, `Invoke`, URI tokens, claims | wallet and bot examples |
| 6 | `SetHook`, `Import`, `SetManifest`, `ClaimReward`, `CronSet`, remarks | coverage table complete |
| 7 | Remaining watchers, documentation, packages | dry run of the release |

Each phase ends with its own integration tests.

**The branch goes to `dev` as one pull request when:**

1. Sections 4 to 12 are implemented and the coverage table has no empty cell. A row that cannot be tested on the
   stand or testnet names the reason and the vector used instead.
2. Every operation in the table ended with the expected result **and** the expected change in the ledger. Being in a
   ledger is not enough, since failed transactions are too.
3. All XRPL tests and package validation are green, and the only differences are those in 6.3.
4. The explorer example has read 1,000 consecutive mainnet ledgers and 1,000 spread over the whole history, in strict
   mode that counts members no model knows. The count is zero, or each member is listed with a reason. Every readable
   type occurs at least once, from vectors if not there.
5. Every watcher has passed and has failed on purpose.

## 14. Alternatives

- **A fork.** Fastest start. Every later fix in transport, codec or keys is made twice.
- **One package for both networks.** Least code. The compiler stops telling the networks apart.
- **`Xahau` on top of `Xrpl`.** No core to extract. A wrong `Payment` compiles.
- **Chosen: a shared core and two independent libraries.** The price is moving existing code, in phases 1 and 3.

## 15. Risks

| Risk | What limits it |
| --- | --- |
| The codec change alters XRPL bytes | recorded bytes; nothing else in that pull request |
| Extracting the transport breaks reconnection | list approved first; move and behavior change apart; existing tests |
| `feat/xahau` drifts from `dev` | weekly merges; shared code first |
| Xahau changes during the work | pinned release; watchers for definitions, amendments and releases from phase 2 |
| Long-term cost of a second protocol | watchers; everything excluded is listed with a reason |

## 16. Decided by the owner on 2026-12-23

1. **Package id:** `Xahau`.
2. **`XrplWallet` and `XrplClient` refuse to sign and submit for Xahau** (6.3). It is released as a breaking change.
3. **Quoting for Xahau** is not part of this feature. It is the next one, below.

## 17. Next: quoting and path finding for Xahau

Kept here so that it is not lost. It starts after this branch has been merged. Its first step is a specification of its own.

**What users get.** What `Xrpl.Amounts` gives on XRPL: the price of an amount against the order book, the result of a payment
through several books, and local path finding, without asking the node for each. Bots need it first. Until then they have
`book_offers` and `ripple_path_find`.

**Why it is separate.** The engine is a port of rippled 3.5.0. `xahaud` split off earlier and has rules of its own. Known today:

- it has no AMM and no MPT, so whole branches do not apply; `xahaud` is writing AMM support now;
- `fixFillOrKill`, `fixReducedOffersV1` and `V2` are enabled there, while the later cleanup amendments of rippled do not exist;
- balances can be partly locked by token escrows and channels (`LockedBalance`), which changes what an offer can deliver;
- hooks can reject a payment, which no offline calculation can predict.

**What it needs.** The differences between the payment engines of the two releases, file by file; `LedgerRules` that know which
network they describe; results compared with the stand and with real transactions, as was done for XRPL; a watcher over the
`xahaud` sources of the engine.

**What this feature must leave ready for it.** Nothing in `Xahau` may prevent a dependency on an engine later. `Xrpl.Amounts` stays
in `Xrpl` for now; whether its arithmetic moves to a shared package is the first question of that specification.
