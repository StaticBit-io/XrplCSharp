# What moves to `Xrpl.Core`

Date: 2026-12-24. Task 3.1 of `plans/2026-12-23-xahau-support.md`; sections 5 and 6 of the specification.
Base: `feat/xahau` at 32e6e94f. Status: for independent review, before 3.2 starts.

The result was tried, not only planned: the real `Connection` and `RequestManager` were split and moved in a scratch copy,
packed against the published `Xrpl` 11.32.1, and used by a program compiled against that package (section 5).

## 1. Decisions

1. **`Connection` and `RequestManager` keep their names, nesting and public signatures** and get a base class in the core.
   Everything without an XRPL type moves up, **except public fields**. The runtime looks for a method, a property or an event
   in the base classes of the type named by the caller. It does not do that for a field: an application compiled against
   11.32.1 that reads `connection.ws` failed with `MissingFieldException` when the field stood in the base class. So `ws`,
   `timer` and `connectionManager` stay declared on `Connection`, and the core reaches them through members it asks for.
2. **New core types live in the namespace `Xrpl.Core`**, moved ones keep theirs. A user of `using Xrpl.Client;` gets no new
   names in completion and no ambiguity with names of his own. `SessionRejectedException` is the exception: users catch it,
   so it stands in `Xrpl.Client.Exceptions` with its siblings.
3. **`Xrpl` reads its own envelope.** The core has a default reader, but `RequestManager` overrides it with the
   `ErrorResponse` it reads today and carries that object along. Public `HandleResponse` returns it, a frame is not read
   one time more, and the frames that are refused stay the same.
4. **A stream frame goes to the library whole.** The core checks the session and the order, and knows nothing of the content.
5. **After `Xrpl.Core` 1.0.0 no abstract member is added to a public class.** NuGet may pair an older `Xrpl` with a newer
   core, and its `Connection` would then fail to load. New hooks are virtual with a default.
6. **A member that existed before stays without nullable annotations**: annotating it would give new warnings to users. The
   project does not set `<Nullable>`; `#nullable enable` stands only in files whose members are all new. That is why the two
   base classes are `partial`.
7. **Every new protected member begins with `Core`.** A name inherited by `Connection` wins over a type inside every subclass a
   user has. With a property `Socket`, a subclass that says `Socket.OSSupportsIPv4` did not compile any more.

## 2. Types

"Forward" is a `TypeForwardedTo` in `Xrpl/TypeForwards.cs`. `Models/Utils` is outside the folders of the task and is here
because `StringConversion` needs one type of it. Compiler-generated and private nested types go with their declaring type.

**`Xrpl/Client`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `ConnectionManager` | moves | | yes |
| `ConnectionSession` | moves | internal, so no forward; becomes the holder of the admission state in 3.5 | no |
| `OnError` | moves | | yes |
| `OnWarning` | moves | | yes |
| `OnServerWarning` | stays | `RippleResponseWarning` | - |
| `OnConnected` | moves | | yes |
| `OnDisconnect` | moves | | yes |
| `OnPing` | moves | | yes |
| `OnLedgerClosed` | stays | stream model | - |
| `OnTransaction` | stays | stream model | - |
| `OnValidationReceived` | stays | stream model | - |
| `OnManifestReceived` | stays | stream model | - |
| `OnPeerStatusChange` | stays | stream model | - |
| `OnConsensusPhase` | stays | stream model | - |
| `OnPathFind` | stays | stream model | - |
| `OnBookChanges` | stays | stream model | - |
| `OnServerStatus` | stays | stream model | - |
| `SessionEndReason` | moves | | yes |
| `OnSessionEnded` | moves | `SessionEndReason` | yes |
| `IXrplClient` | stays | XRPL client surface | - |
| `XrplClient` | stays | XRPL client surface | - |
| `ClientOptions (nested)` | stays | derives from `ConnectionOptions` | - |
| `AdminCredentials` | moves | | yes |
| `RequestManager` | **split** | section 3 | no |
| `XrplRequest (nested)` | stays | built from `PendingRequest` | - |
| `XrplGRequest (nested)` | stays | built from `PendingRequest` | - |
| `ResolvedResponse` | stays | `BaseResponse` | - |
| `TaskInfo` | moves | `internal TimeoutTimer` is used only by the request table | yes |
| `SocketFailureReason` | moves | | yes |
| `WebSocketClient` | moves | its `internal` members are used only by the transport | yes |
| `XrplResponse<T>` | stays | `BaseResponse`, `RawJson` | - |
| `XrplResponse` | stays | XRPL client surface | - |
| `XrplResponseTaskExtensions` | stays | XRPL client surface | - |
| `ConnectionCloseSeverity` | moves | | yes |
| `RequestFailurePolicy` | moves | | yes |
| `XrpConnectionState` | moves | | yes |
| `ConnectionTransitionKind` | moves | | yes |
| `ReconnectInfo` | moves | | yes |
| `ConnectionStopReason` | moves | | yes |
| `ConnectionWaitOutcome` | moves | | yes |
| `ConnectionStatusInfo` | moves | `ReconnectInfo`, `ConnectionStopReason`, `XrpConnectionState`, `ConnectionCloseSeverity` | yes |
| `Connection` | **split** | section 3 | no |
| `ConnectionOptions (nested)` | stays | derives from `TransportOptions`, declares nothing | - |

**`Xrpl/Client/Exceptions`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `AmountOutOfRangeException` | stays | amounts | - |
| `TransactionFailedException` | stays | transaction result | - |
| `TransactionExpiredException` | stays | transaction outcome | - |
| `TransactionWaitCanceledException` | stays | transaction outcome | - |
| `TransactionOutcomeUnknownException` | stays | transaction outcome | - |
| `XrplErrorCategory` | stays | XRPL error classification | - |
| `XrplErrorClassifier` | stays | XRPL error classification | - |
| `XrplErrorCodes` | stays | XRPL error classification | - |
| `XrplErrorInfo` | stays | XRPL error classification | - |
| `XrplErrorSubject` | stays | XRPL error classification | - |
| `RippleException` | stays | base of amount and transaction errors only; the transport never throws it | - |
| `XrplException` | moves | base of the family | yes |
| `RequestTooLargeException` | moves | text of the message stays, `ConnectionOptions.MaxRequestBytes` included | yes |
| `RippledException` | stays | `ErrorResponse` | - |
| `RippledErrorParser` | stays | text of rippled | - |
| `UnexpectedException` | stays | unused by the transport | - |
| `ConnectionException` | moves | | yes |
| `NotConnectedException` | moves | | yes |
| `ClientDisconnectedException` | moves | | yes |
| `ReconnectExhaustedException` | moves | | yes |
| `ConnectionClosedPermanentlyException` | moves | | yes |
| `RequestRefusedException` | moves | | yes |
| `ConnectHandlerFailedException` | moves | | yes |
| `NotConnectingException` | moves | | yes |
| `ConnectionSupersededException` | moves | `ConnectionTransitionKind` | yes |
| `DisconnectedException` | moves | | yes |
| `RippledNotInitializedException` | stays | unused by the transport | - |
| `TimeoutException` | moves | thrown by the request table, read by the transport | yes |
| `ResponseFormatException` | moves | thrown by the request table | yes |
| `ValidationException` | moves | `KeyDerivation` throws it (3.4) | yes |
| `XRPLFaucetException` | stays | faucet | - |
| `NotFoundException` | stays | thrown by sugar only | - |

**`Xrpl/Client/Extensions`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `AffectedNodeExtensions` | stays | XRPL models | - |
| `EmumExtensions` | stays | not needed by the transport | - |
| `EnumerableExtensions` | stays | not needed by the transport | - |

**`Xrpl/Client/Json`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `JsonMemberReader` | stays | internal, over `JsonSlice` | - |
| `JsonSerializerOptionsCache` | stays | internal | - |
| `JsonSlice` | stays | internal; the core reads bounds itself | - |
| `RawJson` | stays | promises the converters of `XrplJsonOptions` | - |
| `XrplJsonOptions` | stays | every XRPL converter | - |

**`Xrpl/Client/Json/Converters`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `CurrencyConverter` | stays | converter for an XRPL model or option set | - |
| `IssuedCurrencyConverter` | stays | converter for an XRPL model or option set | - |
| `DecimalOrNullConverter` | stays | converter for an XRPL model or option set (internal) | - |
| `DictionaryObjectConverter` | stays | converter for an XRPL model or option set | - |
| `EnumMemberValueConverter<T>` | stays | converter for an XRPL model or option set | - |
| `FromStringDateTimeConverter` | stays | converter for an XRPL model or option set | - |
| `GatewayBalancesResponseConverter` | stays | converter for an XRPL model or option set | - |
| `GenericStringConverter<T>` | stays | converter for an XRPL model or option set | - |
| `JsonSliceConverter` | stays | converter for an XRPL model or option set (internal) | - |
| `LONFTokenConverter` | stays | converter for an XRPL model or option set | - |
| `LedgerBinaryConverter` | stays | converter for an XRPL model or option set | - |
| `LedgerEntryTypeConverter` | stays | converter for an XRPL model or option set | - |
| `LedgerEntryTypeNameConverter` | stays | converter for an XRPL model or option set | - |
| `LedgerIndexConverter` | stays | converter for an XRPL model or option set | - |
| `NodeConverterBase<TNode>` | stays | converter for an XRPL model or option set | - |
| `ModifiedNodeConverter` | stays | converter for an XRPL model or option set | - |
| `CreatedNodeConverter` | stays | converter for an XRPL model or option set | - |
| `DeletedNodeConverter` | stays | converter for an XRPL model or option set | - |
| `LOConverter` | stays | converter for an XRPL model or option set | - |
| `LenientXrplNumberConverter` | stays | converter for an XRPL model or option set | - |
| `MetaBinaryConverter` | stays | converter for an XRPL model or option set | - |
| `NumberOrStringConverter` | stays | converter for an XRPL model or option set | - |
| `OracleAsciiValidation` | stays | converter for an XRPL model or option set (internal) | - |
| `AssetPriceConverter` | stays | converter for an XRPL model or option set | - |
| `OracleCurrencyConverter` | stays | converter for an XRPL model or option set | - |
| `AggregatePriceAssetConverter` | stays | converter for an XRPL model or option set | - |
| `OracleBlobConverter` | stays | converter for an XRPL model or option set | - |
| `PermissionValueConverter` | stays | converter for an XRPL model or option set | - |
| `QueuedTransactionTxConverter` | stays | converter for an XRPL model or option set | - |
| `RippleDateTimeConverter` | stays | converter for an XRPL model or option set | - |
| `ScientificDecimalConverter` | stays | converter for an XRPL model or option set | - |
| `ServerFeaturesConverter` | stays | converter for an XRPL model or option set | - |
| `SignatureObjectConverter` | stays | converter for an XRPL model or option set | - |
| `StringOrArrayConverter` | stays | converter for an XRPL model or option set | - |
| `TransactionOrHashConverter` | stays | converter for an XRPL model or option set | - |
| `TransactionRequestConverter` | stays | converter for an XRPL model or option set | - |
| `TransactionResponseConverter` | stays | converter for an XRPL model or option set | - |
| `TransactionTypeConverter` | stays | converter for an XRPL model or option set | - |
| `TransactionTypeNameConverter` | stays | converter for an XRPL model or option set | - |
| `UInt64HexJsonConverter` | stays | converter for an XRPL model or option set | - |
| `UInt64StringJsonConverter` | stays | converter for an XRPL model or option set | - |
| `UnixDateTimeConverter` | stays | converter for an XRPL model or option set | - |

**`Xrpl/Models/Subscriptions`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `BaseResponse` | stays | model | - |
| `RippleResponseWarning` | stays | read by a converter of `Xrpl` | - |
| `WarningDetailsConverter` | stays | model (internal) | - |
| `BaseStream` | stays | model | - |
| `BookChangesStream` | stays | model | - |
| `BookChange` | stays | model | - |
| `ConsensusStream` | stays | model | - |
| `ErrorResponse` | stays | model | - |
| `ManifestStream` | stays | model | - |
| `OrderBookStream` | stays | model | - |
| `PathFindStream` | stays | model | - |
| `PeerStatusStream` | stays | model | - |
| `ResponseStreamType` | stays | stream names of rippled | - |
| `ServerStatusStream` | stays | model | - |
| `TransactionStream` | stays | model | - |

**`Xrpl/Utils`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `CrossChainPayment` | stays | XRPL model, hash or amount | - |
| `CurrencyCodec` | stays | `Currency` | - |
| `Derive` | stays | XRPL model, hash or amount | - |
| `BalanceChanges` | stays | XRPL model, hash or amount | - |
| `Utilities` | stays | XRPL model, hash or amount | - |
| `ParseMPTID` | stays | XRPL model, hash or amount | - |
| `ParseNFTID` | stays | XRPL model, hash or amount | - |
| `SignPmntChannelClaim` | stays | XRPL model, hash or amount | - |
| `StringConversion` | moves | needs `HexStringHelper` | yes |
| `DateTimeUtils` | moves | | yes |
| `VerifyPmntChannelClaim` | stays | XRPL model, hash or amount | - |
| `BigIntegerExtensions` | stays | XRPL model, hash or amount | - |
| `XrpConversion` | stays | text says XRP | - |

**`Xrpl/Utils/Hashes`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `HashLedgerHeaderOptions` | stays | XRPL ledger hashing | - |
| `HashLedger` | stays | XRPL ledger hashing | - |
| `HashPrefix` | stays | XRPL ledger hashing | - |
| `Hashes` | stays | XRPL ledger hashing | - |
| `LedgerSpace` | stays | XRPL ledger hashing | - |
| `Sha512HalfUtil` | stays | XRPL ledger hashing | - |

**`Xrpl/Utils/Hashes/ShaMap`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `InnerNode` | stays | XRPL ledger hashing | - |
| `LeafNode` | stays | XRPL ledger hashing | - |
| `Node` | stays | XRPL ledger hashing | - |
| `NodeType` | stays | XRPL ledger hashing | - |
| `SHAMap` | stays | XRPL ledger hashing | - |

**`Xrpl/Wallet`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `BatchSigningHelper` | stays | signs or composes XRPL transactions | - |
| `CoSigningEngine` | stays | signs or composes XRPL transactions (internal) | - |
| `WalletSugar` | stays | signs or composes XRPL transactions | - |
| `Funded (nested)` | stays | with its declaring type | - |
| `FaucetAccount (nested)` | stays | with its declaring type | - |
| `FaucetWallet (nested)` | stays | with its declaring type | - |
| `FaucetNetwork (nested)` | stays | with its declaring type | - |
| `Baseline (nested)` | stays | with its declaring type | - |
| `PollOutcome (nested)` | stays | with its declaring type | - |
| `LoanSigningHelper` | stays | signs or composes XRPL transactions | - |
| `RFC1751` | moves | 3.4; declared in the global namespace, stays there | yes |
| `SignatureComposer` | stays | signs or composes XRPL transactions | - |
| `SignatureRole` | stays | signs or composes XRPL transactions | - |
| `Signer` | stays | signs or composes XRPL transactions | - |
| `SignerUtilities` | stays | signs or composes XRPL transactions | - |
| `ByteArrayComparer (nested)` | stays | with its declaring type | - |
| `SponsorSigningHelper` | stays | signs or composes XRPL transactions | - |
| `XChainAttestationSigner` | stays | signs or composes XRPL transactions | - |
| `XrplSigningKey` | stays | signs transactions; key material goes through 3.4 | - |
| `SignatureResult` | stays | typed transactions | - |
| `TextWalletKdf` | moves | 3.4: parameter of key derivation; no second enum | yes |
| `XrplWallet` | stays | keeps every member; derivation is delegated in 3.4 | - |
| `XummExtension` | moves | 3.4: secret numbers | yes |

**`Xrpl/Models/Utils`**

| Type | | Why, and the types of these folders in its signature | Forward |
| --- | --- | --- | --- |
| `HexStringHelper` | moves | | yes |

New in the core: `LedgerConnection`, `LedgerRequestManager`, `TransportOptions`, `PendingRequest`, `ResponseEnvelope` (3.2);
`LedgerKey`, `KeyDerivation`, `DerivedKey` (3.4); `SessionAdmission`, `ISessionRequests`, `SessionRejectedException` (3.5).

Nothing in `Client/Json` moves. Small converters without a model, `UInt64HexJsonConverter` for one, can be forwarded later if
`Xahau` needs them. Each type that moves later raises the lowest `Xrpl` that can stand next to the core (section 5).

## 3. The two split classes

| | Stays in `Xrpl` | Moves to the base class |
| --- | --- | --- |
| `Connection` | the public fields `ws`, `timer`, `connectionManager`, `requestManager`; constructor, `ConnectionOptions`, `config`, `ChangeServer`, `Request`, `GRequest`, `Base64Encode`, `Base64Decode`, the ten events with a model: `OnServerWarning`, `OnLedgerClosed`, `OnTransaction`, `OnValidationReceived`, `OnManifestReceived`, `OnPeerStatusChange`, `OnConsensusPhase`, `OnPathFind`, `OnBookChanges`, `OnServerStatus` | everything else: `url`, the counters, `Connect`, `Disconnect`, `DisconnectAndWaitAsync`, the three waits, `State`, `IsConnected`, `GetUrl`, `OnMessage`, `WebsocketSendAsync`, `CurrentConnectionState`, the events `OnError`, `OnWarning`, `OnConnected`, `OnDisconnect`, `OnSessionEnded`, `OnPing`, `OnConnectionStatus`, and all private state |
| `RequestManager` | constructor, `XrplRequest`, `XrplGRequest`, `CreateRequest`, `CreateGRequest`, `HandleResponse`, `Resolve` | both tables, `Reject`, `RejectAll`, `RejectAllWithCancellation`, `DeletePromise` |

- `Base64Encode` and `Base64Decode` stay although nothing in them is XRPL: `using static Xrpl.Client.Connection` does not import
  static members of a base class. The core encodes its header itself.
- `config` becomes a view: `(ConnectionOptions)Options`. There is one field, so `ChangeServer` still publishes server and options
  under one lock, and the object a caller passed is still the object he gets back, `ClientOptions` included.
- The four fields are public and a user may assign them. The base class therefore asks for them every time and never keeps
  them. `CoreSocket` and `CoreAttemptTimer` return a reference to the field, so there is one storage and an assignment from either
  side is seen by the other, as today. `ws` stays `volatile`; the base class uses `Volatile.Read` and `Volatile.Write`.
  For `Xahau` this is a gain: its fields are private.
- The keep-alive ping was the only request the transport sent through `Request`. It becomes a request of the core itself:
  same JSON, same credentials, and the same check of the result: an object passes, a missing one and `null` count as an empty
  object, anything else is a failed ping. An `internal` flag on `TaskInfo` marks such a request, and only the flag keeps it away
  from `CoreCreateResult`: a user may ask for `GRequest<JsonElement, R>` himself.

### Non-public members that cross the boundary

Found with the check of section 5. No type that stays, other than the two split ones, uses a non-public member of a type that
moves. Between the halves of the split types:

| Used by what stays | Replaced by |
| --- | --- |
| `Connection.EnsureConnectionForRequest`, `GetAdminCredentials`, `SendOrReject` (`Request`, `GRequest`) | `CoreSendAsync` |
| `TakeOver`, `ConnectCoreAsync`, `SetConnectionState` and thirteen more (`ChangeServer`) | `CoreChangeServerAsync` |
| `OnError`, `OnWarning` raised by the stream dispatch | `CoreRaiseErrorAsync`, `CoreRaiseWarningAsync`, `CoreHasErrorHandler`, `CoreHasWarningHandler` |
| `lastActivityTime`, set by the stream dispatch | set by the core before it calls `CoreDispatchStreamAsync` |
| `RequestManager.promisesAwaitingResponse`, `timeoutsAwaitingResponse`, `DisposeTimeout`, `RejectOwned`, `CompleteWithResult`, `TaskInfo.TimeoutTimer` | `CoreRegister`, `CoreComplete` |
| `ApplyAdminCredentials` | `CoreApplyAdminCredentials` |

| Used by what moves | Replaced by |
| --- | --- |
| `config` and the options | `CoreOptions`, `TransportOptions` |
| `requestManager` | `CoreRequests` |
| `RequestManager.HandleResponse`, `BaseResponse` | `CoreHandleFrame`, `ResponseEnvelope` |
| `XrplErrorClassifier.Classify` | `CoreDescribeError` |
| `OnServerWarning`, `RippleResponseWarning` | `CoreDispatchWarningsAsync` |
| `ProcessStreamMessageAsync` | `CoreDispatchStreamAsync` |
| `Request`, `XrplResponse<T>` (ping) | a request of the core |
| `ws`, `timer`, `connectionManager` | `CoreSocket`, `CoreAttemptTimer`, `CoreWaiters` |
| `BaseResponse` bounds of `result` | `ResultOffset`, `ResultLength`; `BaseResponse` gets an `internal` accessor inside `Xrpl` |

Tests keep their access: `Xrpl.Core` gives `InternalsVisibleTo` to `Xrpl.Tests` and `Xahau.Tests`. They use `ActiveSessionId`, `IsMessageProcessorRunning`, `IsPingTimerRunning`, `IOnMessageFastPath`,
`MarkActiveSessionRetiringForTests`, `CompleteStreamChannelWriterForTests` of the connection, reachable through `Connection`
as before, and `OnConnectionError`, `OnDisconnect`, `OnError`, `OnMessageReceived` of `WebSocketClient`.
`TestURequestManagerCancellation` reads private fields and gets `PendingCount` and `TimerCount`, as planned.

## 4. Contracts

These declarations, bodies replaced by `throw`, were compiled as a core of their own. `Xrpl` and a small Xahau connection were
compiled against that assembly, and the same two against the experimental implementation. `TransportOptions` has the 18 settable
properties of `ConnectionOptions`, names and defaults unchanged.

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

    // Both admin_user and admin_password, or null. From 3.5, the one place that knows the rule.
    protected static AdminCredentials? CoreGetAdminCredentials(TransportOptions options) => throw null!;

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

### What the overridable members may rely on, and what is asked of them

**No event and no overridable member that does work is called under a lock of the transport.** The four that only return a field
are, and must do nothing else. The semaphore of the connect attempt is held while the synchronous part of an `OnConnected`
handler runs, and the receive loop starts only after that part returns. **Code there that blocks a thread on an answer, or on
`Connect` or `ChangeServer`, never gets it.** It has to await.

| Member | Called on | Overlap | If it throws |
| --- | --- | --- | --- |
| `CoreRequests`, `CoreWaiters`, `CoreSocket`, `CoreAttemptTimer` | any thread, also under `_transitionLock` | yes | not allowed |
| `CoreReadEnvelope`, `CoreCreateResult`, `CoreCreateNodeError`, `CoreDescribeError` | the receive loop, synchronously: that socket receives nothing until they return. Also the thread of whoever calls public `HandleResponse`, `Resolve` or `OnMessage` | one at a time per socket, but a retiring socket overlaps the new one, and direct callers overlap both. **Keep no state between calls** | from the first three: `OnError` with `badMessage`, or, from a direct call of `HandleResponse` or `Resolve`, to the caller. `CoreCreateResult` and `CoreCreateNodeError` have the request rejected first, with an `XrplException` that holds the exception. `CoreDescribeError`: the text of the original error is used |
| `CoreDispatchStreamAsync` | one background reader, in the order of arrival. A frame without a queue (before the first connect, after a disconnect) runs on its own task and out of order | a reader stuck in a handler is left behind after 2 seconds, so an old one can overlap a new one | `OnError` with `streamHandlerError`, and the next frame follows. `OperationCanceledException` is dropped silently |
| `CoreDispatchWarningsAsync` | a pool thread, after the response has been completed | yes | lost |

- The session of a frame is checked right before `CoreDispatchStreamAsync`. The library parses, raises `OnError` with
  `badMessage` itself if it cannot, raises warnings, then the event, in this order and awaited one by one. `frame` is null only
  after `OnMessage(null)`.
- `CoreDispatchWarningsAsync` runs only when `HasWarnings` is set. It makes text from the frame only if somebody listens.
- `frame` is an array of exact size that nobody reuses. The envelope and the result may keep it.
- What a missing or `null` result means is the library's decision; `Xrpl` reads both as an empty object, as today.
- `CoreComplete` is for a response that did not come through `CoreHandleFrame`; only then `frame` may be null.
- `CoreRaiseErrorAsync` and `CoreRaiseWarningAsync` pass on what the handler throws. With several handlers all are called and
  only the last one is awaited, as today.
- `CoreSendAsync` waits for the connection by the policy, then calls `create`, then writes. `create` runs only when the client is
  connected, so a refused request leaves nothing in the table. It hands the caller's token to `CoreRegister`, and does not throw
  after that call: nobody would remove the entry.
- `create` gets the options as they are after the wait, read once. Admin credentials and the default timeout come from that object:
  another thread can replace server and options meanwhile, and two reads could mix those of two servers. From 3.5 they are read
  under the same lock as the session the request is written on. The credentials come from `CoreGetAdminCredentials(options)`.
- `CoreRegister` calls `command` only when the timeout expires. If it throws, the text says `unknown`. In 11.32.1 such a request
  lost its timeout.
- `CoreHandleFrame` looks an id up once and completes or rejects exactly that entry. A request that takes the id while
  `CoreCreateResult` or `CoreCreateNodeError` runs is left alone.
- The options given to `CoreChangeServerAsync` must be of the library's own type. This is not checked: `config` of `Connection`
  throws `InvalidCastException` after a plain `TransportOptions`.
- A `PendingRequest` carries the session it was written on, or none if the socket is not that of the active session: a user can
  put his own into `ws`. A frame comes with the session of its socket. In 3.2 this changes
  nothing. From 3.5 a frame completes only a request of the same session, or one bound to none (public `CreateRequest`); a frame
  without a session (public `HandleResponse`, `OnMessage`) completes any, as today. A late send failure rejects only that very
  entry, not a new request with the same id.
- `PendingRequest.Promise` continues asynchronously; the caller never resumes on the receive loop.
- Requests are rejected after the socket has left `ws`, so one sent from such a continuation sees no connection. The exception:
  when the client gives up on a failing `OnConnected`, it rejects first and takes the socket out after (`connection.cs:3692`, `3699`).
- The classes are not disposable. The client's `Dispose` starts `Disconnect` and does not wait for it.

### Where `Xrpl` differs from 11.32.1

Found in the review of 3.2 and accepted. None comes from what a node sends.

| Case | 11.32.1 | Now |
| --- | --- | --- |
| The JSON of the ping that waits for its answer, when the application has changed `XrplJsonOptions.Default` or the text holds a lone surrogate | written and read with these options | written and read without options, since the core has none (5.3 of the specification). A result with a trailing comma, which the envelope accepts with `AllowTrailingCommas`, is a failed ping. `WriteIndented` has no effect on the ping |
| The error classifier throws while a bad frame is reported, for example on a response with a null among its warnings | the task of `OnMessage` fails and nothing is reported | `OnError` with the text of the original error; the task completes |
| Reading an error response throws | the request waits for its timeout | rejected at once |
| The command of a request cannot be read when its timeout expires | the request never times out | times out, the text says `unknown` |
| A response with warnings and no listener | nothing | a task on the pool that finds no listener. A handler added right after the response can still get the warning |
| The text of a warning for `OnMessage(string)` | the string that was passed in | made from its bytes, so a lone surrogate is replaced |
| `Resolve(id, null)` for a ping that waits | fails the ping | counts as a missing result |

### Exceptions out of event handlers

| Handler | Today, and after the move |
| --- | --- |
| `OnConnected` | handled: `OnError`, then a reconnect with growing delay; after `MaxReconnectAttempts` failures in a row the client stops with `ConnectHandlerFailed` |
| `OnConnectionStatus`, `OnSessionEnded` | contained and dropped |
| `OnError` | contained, or lost with its task; the connection goes on |
| `OnPing` | contained: `OnError` with `pingHandlerError`, except for `OperationCanceledException`, `ObjectDisposedException` and `NotConnectedException`, which are dropped. Up to 11.33.0 an exception in the ping that waits for an answer counted as a failed ping and the client reconnected; one of the three from the handler of `Ping` kept the ping from being sent |
| `OnDisconnect` | contained since 11.33.0 (#394), at all three calls: `OnSessionEnded` and the reconnect, or the announcement of a close for good, follow. The exception goes to `OnError` with `disconnectHandlerError`; nobody waits for that handler, so one that waits for the connection does not hold up the reconnect. Up to 11.32.1 it was not handled: after a close the client stayed without a socket in the state `Connected`, and a failed first attempt was not retried. A handler that does not return holds up the later announcements of that close, and the reconnect only when no loop is running yet (section 8) |

### Which close ends the client

The code of the close decides, unless the application or the transport has retired the connection (`Disconnect`, `ChangeServer`):
that never comes back.

| Code | Every client, as `XrplClient` in 11.32.1 |
| --- | --- |
| 1002, 1003, 1007, 1010 | the client stops with `ClosedPermanently`. They say that one side breaks the protocol, and dialling again would meet the same |
| every other one, or none, **1000 included** | reconnect, with the same delays and limits after each. That covers what a proxy sends: 1001, 1008, 1011, 1012, 1013 and 4000 and above |

- The review of 4.5 took 1000 for a code that ends the client, because a table in the code said `false` for it. The one caller of the
  table added `|| code == 1000`. The table says `true` now and the addition is gone; nothing changes.
- 1000 is needed for more than a polite server: when the transport itself cuts a connection after a `Retry` or a failing `OnConnected`,
  the close can arrive as 1000. If that ended the client, these retries would be lost.
- The attempts are counted until a session is admitted. A server that closes during every admission is left after
  `MaxReconnectAttempts`. One that admits and then closes is dialled again after the first delay each time, without a limit,
  whatever the code: twice `ReconnectBaseDelay`, 4 seconds by default.

## 5. Doubtful cases and their proof

A program compiled against the published `Xrpl` 11.32.1 was run with that package and then, not rebuilt, with the assemblies
of the scratch copy, in which the two classes are split and 41 types forwarded. Its `.deps.json` was updated to name the new
assembly, which is what a package update does. Its output of 53 lines was the same. `dotnet pack` compared the scratch
packages with the published one for both frameworks: no difference that breaks, no suppression needed.

| Case | Result |
| --- | --- |
| Event moved to a base class: `add_` and `remove_` on `Connection` | works |
| Public field moved to a base class: read, written, taken by reference, in an expression tree | **breaks**: `MissingFieldException`, and `dotnet pack` reports `CP0002` for each. `GetField` by name still finds it, which hides the problem |
| The same fields declared on `Connection`, reached from the base class by reference | works, no report |
| Static method called as `Connection.Base64Encode` | works in both places; stays because of the source, see below |
| New DLLs next to the old `.deps.json` | **fails**: every use of `Connection` throws `FileNotFoundException` for `Xrpl.Core`. Replacing only the DLLs is not supported; the release notes say so. Without any `.deps.json` the application runs |
| A subclass of `Connection` that uses `System.Net.Sockets.Socket`, or types of its own named `Options`, `Requests`, `Waiters` | compiles against 11.32.1 and against the names with `Core`. With a base class that had `Socket`, `Options`, `Requests` and `Waiters` each of them was `CS1061` |
| `Xahau` next to an `Xrpl` older than the split | **`CS0433`** where a moved type is named: it is in both `Xrpl.dll` and `Xrpl.Core.dll`. The first `Xrpl` with forwards is the lowest that works. NuGet has no constraint for "conflicts with", so 7.3 documents it |
| Property, delegate to a method, expression tree over a property of the base class | works |
| Reflection by name: `GetEvent`, `GetProperty`, `GetMethod` on `Connection` | finds the inherited public member. `DeclaringType`, `BindingFlags.DeclaredOnly` and private fields see the difference |
| `Type.GetType("Xrpl.Client.WebSocketClient, Xrpl")`, `Assembly.GetType` | follow the forward. `Assembly.GetTypes()` of `Xrpl` no longer lists a moved type |
| `ConnectionOptions` without members of its own: object initializer, defaults, JSON out and in, order of properties, `nameof`, subclass | same text, same values |
| Subclass of `Connection` compiled before the split, with members named `Options`, `Requests`, `RaiseErrorAsync`, `DescribeError` | runs its own. With these names in the base class too, compiling it again gave warnings `CS0108` and `CS0114`; the prefix `Core` avoids that |
| Replaced `requestManager` | used by the transport |
| `RequestManager`: all public methods, both `HandleResponse`, `Resolve` with an envelope that has no frame, timeout text | same results |
| Ten kinds of frames without a connection: events, their order and text | same |
| Exceptions: twelve types caught by their base types, texts | same |
| `const` and default values: `Rejected` as the last enum member, `TextWalletKdf` as a default argument | numbers are compiled into the application, so new members go last |
| `using static Xrpl.Client.Connection` and a static member of a base class | the source does not compile (`CS0103`): `using static` imports only what the class itself declares |

The same program compiled from source against the scratch copy, before the names got their prefix, gave the same output.

The unit tests of `Xrpl.Tests` on the scratch copy, with only `TestURequestManagerCancellation` changed as planned: 2546 passed, none failed. The same with the admission of section 6 added.

## 6. Admission: what an open socket means today

Task 3.5 changes these places. The Xahau connection of the experiment ran against a scripted server: a `submit` issued while the node had not
answered arrived after the answer; a wrong network gave the same exception object to `Connect`, to a waiting request and to a
later one, and the server had received only `server_info`; no answer ended in `ReconnectExhaustedException` after the first
attempt and the two allowed ones; `Disconnect` in the middle did not hang. `server_info` carried no admin credentials, the later
`submit` did.

| Place | Asks today | Has to ask |
| --- | --- | --- |
| `EnsureConnectionForRequest`, `WaitForConnectionAsync`, the shortcut in `Connect` | socket open | session admitted |
| `SendRequestAsync`, under `_transitionLock` | socket open | this session, admitted |
| `ConnectCoreAsync`, before it opens a socket | socket open | socket open, as today |
| `ReconnectLoopAsync`, before and after an attempt | socket open, then drops its counter | waits for the verdict first. Otherwise a node that never answers is tried forever, each time from attempt 1 |
| `RetireCurrentSessionAndReconnectAsync`, when its attempt failed | `IsConnected` | session admitted |
| `OnceOpen` | marks the session opened, starts the reader, releases the waiting | starts the reader, admits, **then** marks it opened and releases. A session that was never admitted ends without `OnSessionEnded` |
| public `IsConnected`, `State` | socket open | socket open, as today |
| the end of `OnceOpen`, the ping timer, both pings | generation, or nothing | this session, its socket, admitted |

Interface, compiled in the same way:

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

    // From 4.5b.
    protected bool CoreIsAdmitted => throw null!;
    protected virtual bool CoreIgnoresFramesBeforeAdmission => true;          // Connection: false
    protected long CoreIgnoredFrames => throw null!;
}
```

**The step**

- Inside `CoreAdmitSessionAsync` only `session.SendAsync` may be used. `Request`, `CoreSendAsync`, `Connect`, `ChangeServer` and the
  waits need an admitted session and cannot complete there, awaited or not.
- It runs on the thread that opens the socket, with the semaphore of the connect attempt held and the receive loop not started,
  until its first `await`. It must not block; `CoreAdmissionTimeout` starts to count at that `await`.
- An exception and a timeout count as `Retry`. A step that is given up may still run and overlap the next one: its `session` is
  dead and its result ignored.
- Its token is cancelled only when the session ends or the step is given up. `Accepted` does not cancel it: what the step has
  started goes on. The source is disposed when both have happened: the step has returned and the session has ended. Until then the
  token stays usable.
- Its requests never carry `admin_user` and `admin_password`: the node is not known to be ours yet. Nothing else is written
  before admission. The `Authorization` header and the other headers of the handshake go out before any admission, by nature.

**What the node sends before the verdict**

- Only the answers to the step's own requests count. Every other frame is dropped: it reaches neither `CoreDispatchStreamAsync` nor
  `CoreDispatchWarningsAsync`, raises no `OnError`, also when it cannot be read, and answers no request that is bound to none. The
  warnings inside an answer to the step are dropped too. Nothing is kept for later: nobody has subscribed yet.
- `CoreIgnoredFrames` counts them, the report of a step that ran out of time says how many it were in its session, and a debug build writes the size of each to the debug output. The content is not
  written anywhere.
- The frame is judged once, when it is received, by the session of its own socket (`ConnectionSession.IsOpened`). That flag is written by
  `TryAdmit` under `_transitionLock`, goes from false to true once and stays, so it is read without the lock. The frames of a
  session that ended without a verdict are dropped as well, while its socket closes.
- `Connection` returns `false` for `CoreIgnoresFramesBeforeAdmission`. Its sessions are admitted before the socket is read, so its first frame
  is dispatched at once in any case. The one difference would be a socket that opened too late to become the connection, for
  example after a user has put his own into `ws`: its frames have always been passed on.
- `CoreIsAdmitted` reads socket, session and admission in one critical section under `_transitionLock`. `XahauClient.IsConnected()` is this.
- What the transport says about the connection is not affected: `OnDisconnect` and the status still carry the reason text of a close
  frame, and the reason of a `Retry`, before the admission too.

**The verdict**

- It is applied under `_transitionLock`, after a second look: same generation, same session, same socket, not retiring. Under that
  lock the admission is only settled. If the session ended or the step was given up, `Cancel` follows outside the lock, as for the
  source of the reconnect loop, and what a callback throws is contained. `Dispose` waits until the step has returned as well.
- Every path that ends a session settles its admission, before it raises `OnDisconnect` and before it releases anyone. The
  session itself cancels the token of the step when it ends, on a task of its own: no path can forget it, and a callback that
  blocks holds neither the lock nor the semaphore of the attempt.
- After a `Retry` the reconnect loop goes on only when the status of the failed attempt has been announced and its requests are
  rejected. A close does not hold it up, so the next session can be there before the callback of the close has finished. That
  callback then rejects the requests of its own session only and starts no second loop.
- A close after which the client does not reconnect is recorded together with the end of the session. The loop ends then, before
  the close is announced.
- `Rejected`: note the cause, announce, reject, disconnect, as for a failing `OnConnected`. The signal that waiters sleep on gets
  the exception itself, in the step that records it. A status handler that calls `ChangeServer` at once therefore cannot turn the
  rejection into success for a caller who waited before. Every caller gets the same exception object. `Connect` and
  `ChangeServer` clear it for later callers; `Disconnect` does not, the server is still the wrong one. The signal is completed with the exception as its result, or a fault is observed
  at once: a shared signal that is faulted and that nobody awaits raises `UnobservedTaskException` in the application.
- The signals are linked, and a waiter follows them from the one he slept on. Somebody who was woken by an ordinary change and
  runs again only after the rejection and the change of the server finds the rejection all the same. `Connect` and
  `ChangeServer` follow them from their takeover, a request from its first look at the connection.
- `WaitForConnectionAsync`, `Connect`, `ChangeServer` and the check before a request throw it; `WaitForConnectionOutcomeAsync` has
  to catch it and return `Rejected`.
- A request is written only on the session it was prepared for. Today another thread can change the server between registering
  and writing: the caller is told "failed", and a `submit` still goes out, to the new server.
- A request of `CoreSendAsync` stands in the table with its session from the first moment, not only after `create` or at the write:
  until then it would count as bound to none, and a late frame of the old socket with the same id could complete it. The core tells
  the manager for which session `create` runs on this thread, so `create` registers on the thread it is called on. If it does not, the
  entry is bound after `create`. A request registered through public `CreateRequest` stays bound to none. `CoreHandleFrame` looks an id up once
  and completes or rejects exactly the entry it checked, not whatever stands under the id a moment later.
- The end of a session makes its socket refuse every message whose write has not begun, in the same critical section. Between the
  look at that mark and the write there are a few instructions without a lock, as before.
- The end of a session takes down which requests are bound to none at that moment. The sweep of the session, by its close, a failing
  `OnConnected`, a `Retry` or a rejection, rejects its own requests and exactly those, whoever owns the connection by then.
  Requests that are registered later are never touched by it.
- The callers of `AwaitConnection` are ended together with the record that the client stops for good.
- **Two visible changes for XRPL**, both in `CHANGES.md`. A request that passed the check on session A and is registered after a server
  switch has rejected what was pending fails with `DisconnectedException`; before, it was written to session B. A close for good ends a
  reconnect that is still running; before, the client announced `ClosedPermanently` and dialled again.

A caller of `AwaitConnection` is ended when the client stops for good (`ClosedPermanently`, `ReconnectExhausted`), with the exception
other waiters get. Before, it could wait until the next `Connect()`, `ChangeServer` or `Disconnect()`.

**Smaller differences of the default client.** Unlike the ones above, each of these needs two things to happen within moments of each other.

1. An `OnConnected` handler that returns after its session was lost does not announce `Connected` and starts no ping timer. If it
   throws then, the callers of `AwaitConnection` are not rejected: they wait for the next session.
2. `OnConnected` is not raised for a session that has ended since it was admitted. The check stands right before the event, outside the
   lock, so an end in between still lets `OnConnected` come after `OnSessionEnded` of the same session. Whatever the handler sends then
   goes to the next session or fails; it is not written on the lost one.
3. A handshake that completes after the attempt timer has given it up is ignored. Before, `OnConnected` was raised for the cancelled socket.
4. A late close does not touch the requests, the ping timer, the message queue or the state of the next session.
5. A second `Connect()` between the handshake and the admission starts a new connection, as one during the handshake does. Before, it
   found the open socket and returned. In the same moment a request does not count the open socket as a connection either: with
   `RequestFailurePolicy.ImmediateFail` it is refused with `RequestRefusedException`, and with `WaitForConnection` it waits for the
   admission. Before, it was sent.
6. The requests of a session that an attempt timer or the reconnect loop has retired are rejected at once. Before, they waited for
   their timeout.
7. A message that waits behind an earlier write when its session ends is not written any more, and the health check leaves a socket
   alone that a user has put into `ws`.

**The end of `OnceOpen` and the ping.** An automatic reconnect keeps the generation (`StartReconnectLoop(closingGeneration)`,
`connection.cs:3958`) and opens a new session. A slow `OnConnected` of session A that returns after B opened passes the check at
3555, announces `Connected` and starts a ping timer that writes to B, before B is admitted. In 3.5 the timer belongs to a
session. The announcement, the start of the timer and both kinds of ping check session, socket and admission.

**Order of the events when a session ends**

| Way | Order, each awaited before the next step |
| --- | --- |
| The socket closes | `OnDisconnect`, `OnSessionEnded`, then the reconnect loop starts and the status follows |
| `ChangeServer` | status `Connecting`, pending requests rejected, `OnSessionEnded`, then the new connection. No `OnDisconnect` |
| Ping timeout, dead socket | status `RestoringConnection`, pending requests rejected, `OnSessionEnded`, then the new connection. No `OnDisconnect` |
| `Connect` over a socket that is no longer open | pending requests rejected, status `Connecting`, `OnSessionEnded`, then the new connection |
| `Disconnect` | status `Disconnected`, `OnSessionEnded`. `OnDisconnect` comes from the close and has no fixed place |
| `OnConnected` failed for the last time | status `Disconnected` with the reason `ConnectHandlerFailed`, pending requests rejected, then `OnSessionEnded` with `UserDisconnected`. `OnDisconnect` comes from the close and has no fixed place. From 3.5 `Rejected` goes the same way with its own reason, but raises no `OnSessionEnded`: that session was never admitted |
| `OnConnected` failed, to be tried again | the loop and the close run side by side. `OnDisconnect` and `OnSessionEnded` come from the close; if the next session is there first, neither comes |

- `OnSessionEnded` comes at most once per session, and only for one that had opened; from 3.5 only for one that was admitted.
  It reports a loss. A handler that awaits a new subscription there waits for the connection that waits for the handler.
  Subscriptions are restored from `OnConnected`, which from 3.5 comes after admission.
- An operation that another thread starts meanwhile does not wait for these handlers.
  The handler of a failed handshake can therefore overlap with `OnConnected` of the connection that such an operation opens.
- A handler of a failed handshake that calls `ChangeServer` or `Connect` dials again without a pause and outside
  `MaxReconnectAttempts`. The handler has to pause and to limit its attempts (documented on the event of both clients).

Task 5.7 needs the identity of the node for `submit` only. `Connection` can start reading it in `CoreAdmitSessionAsync`, return
`Accepted` at once and send the `submit` with `CoreSendAsync(sessionId, create)`. That reading does not use the token of the step,
which is over by then; the end of the session rejects it.

## 7. Corrections to the plan

| Where | Was | Now | Reason |
| --- | --- | --- | --- |
| 3.1 table | "the connection exceptions" | listed one by one; `ValidationException` moves, `RippleException` and `NotFoundException` stay | key derivation throws the first; nothing in the core uses the others |
| 3.1 table | keys and helpers not mentioned | `RFC1751`, `XummExtension`, `TextWalletKdf`, `StringConversion`, `DateTimeUtils`, `HexStringHelper` move | 3.4 and section 3 of the specification need them. `RFC1751` is in the global namespace and stays there |
| 3.2 | `public ConnectionManager connectionManager; // moved up, same name` | stays on `Connection`, with `ws` and `timer`; `CoreWaiters`, `CoreSocket`, `CoreAttemptTimer` in the base class | a field in a base class is not found by a compiled application. 5.1 of the specification is corrected too |
| 3.2 | `Requests`, `Options`, `Raise...` | every new protected member begins with `Core` | decision 7 |
| 3.2 | new types without a namespace | `Xrpl.Core` | decision 2 |
| 3.2 | `DispatchStreamAsync(envelope, frame)` | `CoreDispatchStreamAsync(frame)` | `Xrpl` reads a stream frame as `BaseResponse`, not `ErrorResponse`. An envelope from the core would be a second pass over every frame and could refuse frames that are read today |
| 3.2 | the core reads the envelope | virtual `CoreReadEnvelope`, and `Document` in the envelope | public `HandleResponse` returns `BaseResponse`; without this each response is read once more |
| 3.2 | no way to send | `CoreSendAsync(create, policy, token)` | `Request` and `GRequest` need the private check, credentials and write |
| 3.2 | `Register` without the command | with a delegate for it, and `CoreValidateTimeout`, `CoreApplyAdminCredentials`, `CoreComplete`; an opaque `PendingRequest`; the session of a frame | text of the timeout; the order of checks; public `Resolve`; a GUID that is used again must not complete or reject the wrong request |
| 3.2 | ping not mentioned | a request of the core | it used `Connection.Request` |
| 3.2 | "`Raise...` for the events that moved up" | only `OnError` and `OnWarning` | the others are raised by the transport alone |
| 3.2 | statics not mentioned | `Base64Encode` and `Base64Decode` stay | `using static` |
| 3.3 | members get `EditorBrowsable` | the two base classes too; documentation comments may change (`cref`); no `<Nullable>`; the consumer script requires `Xrpl.Core` | decision 6 |
| 3.4 | new `TextKeyKdf`, "word list" | `TextWalletKdf` moves; the words are in NBitcoin | two enums for one thing; there is no such file |
| 3.4 | algorithm optional everywhere | mandatory in `KeyDerivation` where a seed is generated | `XrplWallet.DEFAULT_ALGORITHM` can be changed by the user and is invisible to the core. Only `FromEntropy` and `FromNormalizedText` read it; `Generate()` has the constant `ed25519` compiled into its callers, secret numbers default to `secp256k1`. No default changes |
| 3.5 | no time limit | `CoreAdmissionTimeout`, enforced by the core from the first `await` | a step that ignores its token would stop the client for good |
| 3.5 | `ISessionRequests` for the step | has `SessionId`, lives as long as the session; `CoreSendAsync(sessionId, create)`; no admin credentials | 5.7; an unknown node |
| 3.5 | `Rejected` | last in both enums | the numbers are compiled into applications |
| 4.5 | `XahauConnection` | `internal sealed` | `WebsocketSendAsync` and `OnMessage` are public in the base class |

## 8. Open risks

1. Closed: an exception out of `OnDisconnect` used to end the client silently. Fixed in `dev` with #394 and carried over (section 4).
   What is left: a handler that never returns holds up the later announcements of that close (`OnSessionEnded`, the status), and the
   reconnect only when no loop is running yet. A loop that runs already goes on without it.
2. `ws` can still be used to send past every check, by anyone who has the `Connection`. The specification says so (6.3).
3. The admission code of the experiment proves that the contract is sufficient. It is not the implementation: races of
   admission with a close, with `ChangeServer` and with a permanent close code need the tests of 3.5. A close code after which the
   client does not reconnect, arriving while the loop waits for the verdict, has to end the loop too.
4. `Xahau` next to an old `Xrpl` does not compile where a moved type is named (section 5). 7.3 documents the lowest version.
5. Reflection over `Connection` with `DeclaredOnly`, or over all types of the assembly `Xrpl`, sees fewer members. No
   validation tool reports it. Three model tests of this repository scan the assembly; none looks for a type that moves.
6. Not tried: `net11.0` at run time (its package was validated), Blazor WebAssembly, trimming and AOT.
