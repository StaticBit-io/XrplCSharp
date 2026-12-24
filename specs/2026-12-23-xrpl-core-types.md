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
6. `Xrpl.Core` does not enable nullable annotations for the project. Moved types have none that a consumer's compiler
   sees today, and annotating them would give new warnings to users. New files start with `#nullable enable`.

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
`Xahau` needs them; moving one is always possible, taking it back is not.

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
  them. `Socket` and `AttemptTimer` return a reference to the field, so there is one storage and an assignment from either
  side is seen by the other, as today. `ws` stays `volatile`; the base class uses `Volatile.Read` and `Volatile.Write`.
  For `Xahau` this is a gain: its fields are private.
- The keep-alive ping was the only request the transport sent through `Request`. It becomes a request of the core itself:
  same JSON, same credentials, result read as `JsonElement`. The admission step uses the same path.

### Non-public members that cross the boundary

Found with the check of section 5. No type that stays, other than the two split ones, uses a non-public member of a type that
moves. Between the halves of the split types:

| Used by what stays | Replaced by |
| --- | --- |
| `Connection.EnsureConnectionForRequest`, `GetAdminCredentials`, `SendOrReject` (`Request`, `GRequest`) | `SendAsync` |
| `TakeOver`, `ConnectCoreAsync`, `SetConnectionState` and thirteen more (`ChangeServer`) | `ChangeServerCore` |
| `OnError`, `OnWarning` raised by the stream dispatch | `RaiseErrorAsync`, `RaiseWarningAsync`, `HasErrorHandler`, `HasWarningHandler` |
| `lastActivityTime`, set by the stream dispatch | set by the core before it calls `DispatchStreamAsync` |
| `RequestManager.promisesAwaitingResponse`, `timeoutsAwaitingResponse`, `DisposeTimeout`, `RejectOwned`, `CompleteWithResult`, `TaskInfo.TimeoutTimer` | `Register`, `Complete` |
| `ApplyAdminCredentials` | the same, protected |

| Used by what moves | Replaced by |
| --- | --- |
| `config` and the options | `Options`, `TransportOptions` |
| `requestManager` | `Requests` |
| `RequestManager.HandleResponse`, `BaseResponse` | `HandleFrame`, `ResponseEnvelope` |
| `XrplErrorClassifier.Classify` | `DescribeError` |
| `OnServerWarning`, `RippleResponseWarning` | `DispatchWarningsAsync` |
| `ProcessStreamMessageAsync` | `DispatchStreamAsync` |
| `Request`, `XrplResponse<T>` (ping) | a request of the core |
| `ws`, `timer`, `connectionManager` | `Socket`, `AttemptTimer`, `Waiters` |
| `BaseResponse` bounds of `result` | `ResultOffset`, `ResultLength`; `BaseResponse` gets an `internal` accessor inside `Xrpl` |

Tests keep their access: `Xrpl.Core` gives `InternalsVisibleTo` to `Xrpl.Tests` and `Xahau.Tests`. They use `ActiveSessionId`, `IsMessageProcessorRunning`, `IsPingTimerRunning`, `IOnMessageFastPath`,
`MarkActiveSessionRetiringForTests`, `CompleteStreamChannelWriterForTests` of the connection, reachable through `Connection`
as before, and `OnConnectionError`, `OnDisconnect`, `OnError`, `OnMessageReceived` of `WebSocketClient`.
`TestURequestManagerCancellation` reads private fields and gets `PendingCount` and `TimerCount`, as planned.

## 4. Contracts

The C# below was compiled, with `Xrpl` on top of it and with a small Xahau connection that references only the core.

```csharp
namespace Xrpl.Core;

public class TransportOptions { /* the 18 settable properties of ConnectionOptions, names and defaults unchanged */ }

public abstract class LedgerConnection
{
    protected LedgerConnection(string server, TransportOptions options);      // validates; options are kept, not copied
    protected TransportOptions Options { get; }
    protected Task ChangeServerCore(string server, TransportOptions options, CancellationToken cancellationToken);
    protected Task<object> SendAsync(Func<AdminCredentials, PendingRequest> create, RequestFailurePolicy? policyOverride, CancellationToken cancellationToken);
    protected bool HasErrorHandler { get; }
    protected bool HasWarningHandler { get; }
    protected Task RaiseErrorAsync(string error, string errorMessage, string message, object data);
    protected Task RaiseWarningAsync(string warning, string message);

    protected abstract LedgerRequestManager Requests { get; }
    protected abstract ConnectionManager Waiters { get; }
    protected abstract ref WebSocketClient Socket { get; }                    // returns the field
    protected abstract ref System.Timers.Timer AttemptTimer { get; }          // returns the field
    protected abstract Task DispatchStreamAsync(byte[] frame);
    protected abstract Task DispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame);
    protected abstract string DescribeError(Exception error);
}

public abstract class LedgerRequestManager
{
    protected internal (ResponseEnvelope Envelope, bool Handled) HandleFrame(byte[] frame);
    protected PendingRequest Register(Guid id, string message, string command, Type resultType, TimeSpan timeout, CancellationToken cancellationToken);
    protected void Complete(Guid id, ResponseEnvelope envelope, byte[] frame);
    protected static void ValidateTimeout(TimeSpan timeout);
    protected static string ApplyAdminCredentials(string json, AdminCredentials credentials);

    protected virtual ResponseEnvelope ReadEnvelope(byte[] frame);            // default: ResponseEnvelope.Read
    protected abstract object CreateResult(ResponseEnvelope envelope, byte[] frame, Type resultType);
    protected abstract Exception CreateNodeError(ResponseEnvelope envelope, byte[] frame);
}

public sealed class PendingRequest { public PendingRequest(Guid id, string message, Task<object> promise); Guid Id; string Message; Task<object> Promise; }

public readonly struct ResponseEnvelope
{
    Guid? Id; string Type; string Status; string Error; bool HasError; bool HasWarnings; int ResultOffset; int ResultLength;
    object Document;                                                          // the library's own envelope, if it made one
    public static ResponseEnvelope Read(byte[] frame);
}
```

### What the overridable members may rely on, and what is asked of them

**No event and no overridable member that does work is called under a lock of the transport.** The four members that only
return a field are, and must do nothing else. The semaphore of the connect attempt is
held while the synchronous part of `AdmitSessionAsync` and of an `OnConnected` handler runs, and the receive loop starts
only after that part returns. **Code there that blocks a thread on an answer, or on
`Connect` or `ChangeServer`, never gets it.** It has to await. This is so today for `OnConnected`.

| Member | Called on | At the same time as others | If it throws |
| --- | --- | --- | --- |
| `Requests`, `Waiters`, `Socket`, `AttemptTimer` | any thread, also under `_transitionLock`; not from the base constructor | yes; only return a field | not allowed |
| `ReadEnvelope`, `CreateResult`, `CreateNodeError` | the receive loop, synchronously: nothing else is received until it returns | no | reported as `badMessage`. From `CreateResult` and `CreateNodeError` the request is rejected first with an `XrplException` that has it inside; without that the caller would wait for the timeout |
| `DescribeError` | the receive loop | no | the text of the original error is used |
| `DispatchStreamAsync` | one background reader, in the order of arrival. A frame without a queue (before the first connect, after a disconnect) runs on its own task and out of order | a reader stuck in a handler is left behind after 2 seconds, so an old one can overlap a new one | `OnError` with `streamHandlerError`, and the next frame follows. `OperationCanceledException` is dropped silently |
| `DispatchWarningsAsync` | a pool thread, after the response has been completed | yes | lost |
| `AdmitSessionAsync` (3.5) | the thread that opened the socket, until its first `await` | no; one per session | counts as `Retry` |

- The session of a frame is checked right before `DispatchStreamAsync`. The library parses, raises `OnError` with `badMessage`
  itself if it cannot, raises warnings, then the event, in this order and awaited one by one. `frame` is null only after
  `OnMessage(null)`.
- `DispatchWarningsAsync` runs only when `HasWarnings` is set. It makes text from the frame only if somebody listens.
- `frame` is an array of exact size that nobody reuses. The envelope and the result may keep it.
- `Complete` is for a response that did not come through `HandleFrame`; only then `frame` may be null.
- `RaiseErrorAsync` and `RaiseWarningAsync` pass on what the handler throws. With several handlers all are called and only the
  last one is awaited, as today.
- `SendAsync` waits for the connection by the policy, then calls `create`, then writes, in this order. `create` runs only when
  the client is connected, so a refused request has no id assigned and leaves nothing in the table.
- `PendingRequest.Promise` continues asynchronously; the caller never resumes on the receive loop.
- Callers in the table are released after the socket has left `ws`. A request from such a continuation sees no connection.
- The classes are not disposable. The client's `Dispose` starts `Disconnect` and does not wait for it.

### Exceptions out of event handlers

| Handler | Today, and after the move |
| --- | --- |
| `OnConnected` | handled: `OnError`, then a reconnect with growing delay; after `MaxReconnectAttempts` failures in a row the client stops with `ConnectHandlerFailed` |
| `OnConnectionStatus`, `OnSessionEnded` | contained and dropped |
| `OnError` | contained, or lost with its task; the connection goes on |
| `OnPing` | contained while the connection is active; in the ping that waits for an answer it counts as a failed ping and reconnects |
| `OnDisconnect` | **not handled.** The code after it is skipped: no `OnSessionEnded`, no reconnect. Tried with the published 11.32.1: the server closes with 1001, the handler throws, and the client stays without a socket in the state `Connected`; a request then waits for the whole `ConnectionAcquisitionTimeout`. 3.2 and 3.3 leave it as it is, because they change no behavior. It needs a fix of its own in `dev` |

## 5. Doubtful cases and their proof

A program compiled against the published `Xrpl` 11.32.1 was run with that package and then, not rebuilt, with the assemblies
of the scratch copy, in which the two classes are split and 41 types forwarded. Its output of 53 lines was the same. `dotnet pack` compared the scratch
packages with the published one for both frameworks: no difference that breaks, no suppression needed.

| Case | Result |
| --- | --- |
| Event moved to a base class: `add_` and `remove_` on `Connection` | works |
| Public field moved to a base class: read, written, taken by reference, in an expression tree | **breaks**: `MissingFieldException`, and `dotnet pack` reports `CP0002` for each. `GetField` by name still finds it, which hides the problem |
| The same fields declared on `Connection`, reached from the base class by reference | works, no report |
| Static method called as `Connection.Base64Encode` | works in both places; stays because of the source, see below |
| Property, delegate to a method, expression tree over a property of the base class | works |
| Reflection by name: `GetEvent`, `GetProperty`, `GetMethod` on `Connection` | finds the inherited public member. `DeclaringType`, `BindingFlags.DeclaredOnly` and private fields see the difference |
| `Type.GetType("Xrpl.Client.WebSocketClient, Xrpl")`, `Assembly.GetType` | follow the forward. `Assembly.GetTypes()` of `Xrpl` no longer lists a moved type |
| `ConnectionOptions` without members of its own: object initializer, defaults, JSON out and in, order of properties, `nameof`, subclass | same text, same values |
| Subclass of `Connection` compiled before the split, with members named `Options`, `Requests`, `RaiseErrorAsync`, `DescribeError` | runs its own; the base class is not disturbed. Recompiled: warnings `CS0108` and `CS0114`, an error only where the user treats warnings as errors |
| Replaced `requestManager` | used by the transport |
| `RequestManager`: all public methods, both `HandleResponse`, `Resolve` with an envelope that has no frame, timeout text | same results |
| Ten kinds of frames without a connection: events, their order and text | same |
| Exceptions: twelve types caught by their base types, texts | same |
| `const` and default values: `Rejected` as the last enum member, `TextWalletKdf` as a default argument | numbers are compiled into the application, so new members go last |
| `using static Xrpl.Client.Connection` and a static member of a base class | the source does not compile (`CS0103`): `using static` imports only what the class itself declares |

The same program compiled from source against the scratch copy: it compiles and gives the same output. The only new diagnostics are the warnings of the subclass above.

The unit tests of `Xrpl.Tests` on the scratch copy, with only `TestURequestManagerCancellation` changed as planned: 2546 passed, none failed. The same with the admission of section 6 added.

### The check

`Tools/CoreBoundary/CoreBoundary.cs` reads compiled metadata: signatures, method bodies, attributes, generic constraints. It fails if a
type of `core-types.txt` mentions one that is not on the list, or if the rest of `Xrpl` uses a non-public member of it.
It runs on today's `Xrpl.dll`: no error for the 42 types that move whole. With `SessionEndReason` taken off the list it reports `OnSessionEnded`. It is committed for 3.2: while everything is still one assembly, the compiler does not
see a wrong reference, and this does. After 3.3 the compiler does the job and the tool can go.

## 6. Admission: what an open socket means today

Task 3.5 changes these places. The Xahau connection of the experiment ran against a scripted server: a `submit` issued while the node had not
answered arrived after the answer; a wrong network gave the same exception object to `Connect`, to a waiting request and to a
later one, and the server had received only `server_info`; no answer ended in `ReconnectExhaustedException` after the first
attempt and the two allowed ones; `Disconnect` in the middle did not hang.

| Place | Asks today | Has to ask |
| --- | --- | --- |
| `EnsureConnectionForRequest`, `WaitForConnectionAsync`, the shortcut in `Connect` | socket open | session admitted |
| `SendRequestAsync`, under `_transitionLock` | socket open | this session, admitted |
| `ConnectCoreAsync`, before it opens a socket | socket open | socket open, as today |
| `ReconnectLoopAsync`, before and after an attempt | socket open, then drops its counter | waits for the verdict first. Otherwise a node that never answers is tried forever, each time from attempt 1 |
| `RetireCurrentSessionAndReconnectAsync`, when its attempt failed | `IsConnected` | session admitted |
| `OnceOpen` | marks the session opened, starts the reader, releases the waiting | starts the reader, admits, **then** marks it opened and releases. A session that was never admitted ends without `OnSessionEnded` |
| public `IsConnected`, `State`, the health check | socket open | socket open, as today |

- The verdict is applied under `_transitionLock`, after a second look: same generation, same session, same socket, not
  retiring. An answer for an earlier session cannot pass that.
- Every path that ends a session settles its admission and cancels the token of the step: a takeover, a close, a new attempt.
  Nothing may run a continuation inline there, the lock is held.
- `Rejected` follows the way that exists for a failing `OnConnected`: note the cause, announce, reject, disconnect. The
  exception that the step gave is thrown to every caller, the same object each time; its stack trace is that of the last throw.
  A takeover by `Connect` or `ChangeServer` clears it.
- **Found on the way.** A request is registered and written without a break, but another thread can change the server between
  the two. The sweep rejects the request, and it is still written, to the new server. For `submit` the caller is told "failed"
  while the transaction is on its way. 3.5 binds a request to the session it was prepared for; `TestUSessionChanges_BetweenPreparingAndWriting`
  has to assert that too.
- Task 5.7 needs the identity of the node for `submit` only. `Connection` can start reading it in `AdmitSessionAsync`, return
  `Accepted` at once and send the `submit` with the session id it was read on.

## 7. Corrections to the plan

| Where | Was | Now | Reason |
| --- | --- | --- | --- |
| 3.1 table | "the connection exceptions" | listed one by one; `ValidationException` moves, `RippleException` and `NotFoundException` stay | key derivation throws the first; nothing in the core uses the others |
| 3.1 table | keys and helpers not mentioned | `RFC1751`, `XummExtension`, `TextWalletKdf`, `StringConversion`, `DateTimeUtils`, `HexStringHelper` move | 3.4 and section 3 of the specification need them. `RFC1751` is in the global namespace and stays there |
| 3.2 | `public ConnectionManager connectionManager; // moved up, same name` | stays on `Connection`, with `ws` and `timer`; `Waiters`, `Socket`, `AttemptTimer` in the base class | a field in a base class is not found by a compiled application. The sentence "owns the connection manager" in 5.1 of the specification is meant in this way |
| 3.2 | new types without a namespace | `Xrpl.Core` | decision 2 |
| 3.2 | `DispatchStreamAsync(envelope, frame)` | `DispatchStreamAsync(frame)` | `Xrpl` reads a stream frame as `BaseResponse`, not `ErrorResponse`. An envelope from the core would be a second pass over every frame and could refuse frames that are read today |
| 3.2 | the core reads the envelope | virtual `ReadEnvelope`, and `Document` in the envelope | public `HandleResponse` returns `BaseResponse`; without this each response is read once more |
| 3.2 | no way to send | `SendAsync(create, policy, token)` | `Request` and `GRequest` need the private check, credentials and write |
| 3.2 | `Register` without the command | with it, and `ValidateTimeout`, `ApplyAdminCredentials`, `Complete` | text of the timeout; the order of checks; public `Resolve` |
| 3.2 | ping not mentioned | a request of the core | it used `Connection.Request` |
| 3.2 | "`Raise...` for the events that moved up" | only `OnError` and `OnWarning` | the others are raised by the transport alone |
| 3.2 | statics not mentioned | `Base64Encode` and `Base64Decode` stay | `using static` |
| 3.3 | members get `EditorBrowsable` | the two base classes too; no `<Nullable>`; the consumer script requires `Xrpl.Core` | decision 6 |
| 3.4 | new `TextKeyKdf`, "word list" | `TextWalletKdf` moves; the words are in NBitcoin | two enums for one thing; there is no such file |
| 3.4 | algorithm optional everywhere | mandatory in `KeyDerivation` where a seed is generated | `XrplWallet.DEFAULT_ALGORITHM` can be changed by the user and is invisible to the core |
| 3.5 | no time limit | `AdmissionTimeout`, enforced by the core | a step that ignores its token would stop the client for good |
| 3.5 | `ISessionRequests` for the step | has `SessionId`, lives as long as the session; `SendAsync(sessionId, create)` | 5.7 |
| 3.5 | `Rejected` | last in both enums | the numbers are compiled into applications |
| 4.5 | `XahauConnection` | `internal sealed` | `WebsocketSendAsync` and `OnMessage` are public in the base class |

## 8. Open risks

1. **An exception out of `OnDisconnect` ends the client silently** (section 4). Old, independent of this work, and more likely to
   be met by `Xahau` users, whose handlers are new. The owner decides about a fix in `dev`.
2. `ws` can still be used to send past every check, by anyone who has the `Connection`. The specification says so (6.3).
3. The admission code of the experiment proves that the contract is sufficient. It is not the implementation: races of
   admission with a close, with `ChangeServer` and with a permanent close code need the tests of 3.5. A close code after which the
   client does not reconnect, arriving while the loop waits for the verdict, has to end the loop too.
4. Reflection over `Connection` with `DeclaredOnly`, or over all types of the assembly `Xrpl`, sees fewer members. No
   validation tool reports it. Three model tests of this repository scan the assembly; none looks for a type that moves.
5. Not tried: `net11.0` at run time (its package was validated), Blazor WebAssembly, trimming and AOT.
