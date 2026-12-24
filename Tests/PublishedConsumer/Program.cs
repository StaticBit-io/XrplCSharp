// Compiled against the published Xrpl package and run against this repository's assemblies
// without a rebuild, so every member used here is a binary contract: a member that was renamed,
// removed or changed its signature fails at JIT time with a Missing*/TypeLoad exception.
// Each check is its own lambda, so one broken member does not hide the others, and its result must
// equal the one the published package gives: a member can keep its signature and change what it does.
// No node is needed: one attempt goes to a port where nothing listens, one to a listener that never
// answers the handshake.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;
using Xrpl.Models.Transactions;
using Xrpl.Models.Utils;
using Xrpl.Utils;
using Xrpl.Wallet;

using static Xrpl.Client.Connection;

const string Url = "ws://localhost:6006";
// The publicly documented genesis account of a standalone network.
const string Seed = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";
const string Destination = "rrrrrrrrrrrrrrrrrrrrBZbvji";
// Taken from a run against the published package.
const string SignedExpected = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh hash=4685FE16D077BB9BA2058A40AD50536B13C8EBF2A668AA2C03FB507C8E7C46A4 blob=120000240000000161400000000000000168400000000000000C73210330E7FC9D56BB25D6893BA3F317AE5BCF33B3291BD63DB32654A313222F7FD020744730450221009BDF41FAE0338BC1DEC64B56ADD1152249746B6FDBD3C1F65E7B68230E4B36490220404E49CDEF4F93C918DA0D9CE3225346E557EC3CC96E5ADA6C70B43531B6BC5A8114B5F762798A53D543A014CAF8B297CFF8F2F937E883140000000000000000000000000000000000000001";
const string EncodedExpected = "120000240000000161400000000000000168400000000000000C8114000000000000000000000000000000000000000183140000000000000000000000000000000000000001";
const string RequestExpected = "{\"command\":\"ping\",\"id\":\"00000000-0000-0000-0000-000000000001\"}";

// Some messages hold a number.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

int failures = 0;

void Check(string name, string expected, Func<string> check)
{
    try
    {
        string actual = check();
        if (string.Equals(actual, expected, StringComparison.Ordinal))
        {
            Console.WriteLine($"ok   {name}: {actual}");
        }
        else
        {
            failures++;
            Console.WriteLine($"FAIL {name}: expected {expected}, got {actual}");
        }
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {e.GetType().Name}: {e.Message}");
    }
}

XrplClient NewClient() => new XrplClient(Url, new XrplClient.ClientOptions { NetworkID = 21337, maxFeeXRP = "2" });

Dictionary<string, object> NewPayment(string account) => new Dictionary<string, object>
{
    ["TransactionType"] = "Payment",
    ["Account"] = account,
    ["Destination"] = Destination,
    ["Amount"] = "1",
    ["Fee"] = "12",
    ["Sequence"] = 1u,
};

Check("XrplClient with ClientOptions", "Connection", () => $"{NewClient().connection.GetType().Name}");

Check("Connection.ConnectionOptions", "RequestTimeout=5", () =>
{
    Connection.ConnectionOptions options = new Connection.ConnectionOptions { RequestTimeout = TimeSpan.FromSeconds(5) };
    return $"RequestTimeout={options.RequestTimeout.TotalSeconds}";
});

Check("OnLedgerClosed handler", "attached", () =>
{
    XrplClient client = NewClient();
    client.OnLedgerClosed += (LedgerStream ledger) => Task.CompletedTask;
    return "attached";
});

Check("XrplWallet.FromSeed and Sign", SignedExpected, () =>
{
    XrplWallet wallet = XrplWallet.FromSeed(Seed);
    SignatureResult signed = wallet.Sign(NewPayment(wallet.ClassicAddress));
    return $"{wallet.ClassicAddress} hash={signed.Hash} blob={signed.TxBlob}";
});

Check("XrplBinaryCodec.Encode", EncodedExpected, () => XrplBinaryCodec.Encode((object)NewPayment(Destination)));

Check("RippledException", "caught expected, error=actNotFound", () =>
{
    try
    {
        throw new RippledException("expected", new ErrorResponse { Error = "actNotFound" });
    }
    catch (RippledException e)
    {
        return $"caught {e.Message}, error={e.Response.Error}";
    }
});

Check("Field.Account", "Account", () => Field.Account.Name);

Check("connection.ChangeServer (compiled, not run)", "resolved", () =>
{
    Connection connection = NewClient().connection;
    Connection.ConnectionOptions connectionOptions = new Connection.ConnectionOptions();
    // Deliberately not async: the call has to sit in the lambda's own body, not in a state
    // machine, for PrepareMethod to resolve it.
    Func<Task> change = () => connection.ChangeServer(Url, connectionOptions);
    // A lambda that is never run is never JIT-compiled, and a missing member would go unnoticed.
    RuntimeHelpers.PrepareMethod(change.Method.MethodHandle);
    return "resolved";
});

Check("connection.requestManager.CreateRequest", RequestExpected, () =>
{
    Connection connection = NewClient().connection;
    RequestManager.XrplRequest request = connection.requestManager.CreateRequest(
        // A fixed id keeps the message the same from run to run.
        new Dictionary<string, object> { ["command"] = "ping", ["id"] = new Guid("00000000-0000-0000-0000-000000000001") },
        Timeout.InfiniteTimeSpan);
    return request.Message;
});

Check("connection.connectionManager", "ConnectionManager", () =>
{
    ConnectionManager manager = NewClient().connection.connectionManager;
    return manager.GetType().Name;
});

Check("connection.config", "MaxRequestBytes=1000000", () => $"MaxRequestBytes={NewClient().connection.config.MaxRequestBytes}");

Check("RawJson.Deserialize<Payment>", "1.5 USD of " + Destination, () =>
{
    byte[] bytes = Encoding.UTF8.GetBytes(
        "{\"TransactionType\":\"Payment\",\"Destination\":\"" + Destination + "\"," +
        "\"Amount\":{\"currency\":\"USD\",\"issuer\":\"" + Destination + "\",\"value\":\"1.5\"}}");
    Payment payment = new RawJson(bytes, 0, bytes.Length).Deserialize<Payment>();
    return $"{payment.Amount.Value} {payment.Amount.CurrencyCode} of {payment.Amount.Issuer}";
});

// The members of Connection and RequestManager that a base class or a moved type could break. The
// expected values are those of the published package.
Connection NewConnection() => new Connection(Url, new ConnectionOptions { MaxReconnectAttempts = 3, AdminUser = "u", AdminPassword = "p" });

Dictionary<string, object> NewCommand(string command) => new Dictionary<string, object> { ["command"] = command };

Check("Connection events without a model", "attached and removed", () =>
{
    Connection c = NewConnection();
    OnError error = (_, _, _, _) => Task.CompletedTask;
    OnWarning warning = (_, _) => Task.CompletedTask;
    OnConnected connected = () => Task.CompletedTask;
    OnDisconnect disconnect = (_, _) => Task.CompletedTask;
    OnPing ping = _ => Task.CompletedTask;
    OnSessionEnded ended = (_, _) => Task.CompletedTask;
    OnServerWarning serverWarning = (_, _) => Task.CompletedTask;
    Action<ConnectionStatusInfo> status = _ => { };
    c.OnError += error;
    c.OnError -= error;
    c.OnWarning += warning;
    c.OnWarning -= warning;
    c.OnConnected += connected;
    c.OnConnected -= connected;
    c.OnDisconnect += disconnect;
    c.OnDisconnect -= disconnect;
    c.OnPing += ping;
    c.OnPing -= ping;
    c.OnSessionEnded += ended;
    c.OnSessionEnded -= ended;
    c.OnServerWarning += serverWarning;
    c.OnServerWarning -= serverWarning;
    c.OnConnectionStatus += status;
    c.OnConnectionStatus -= status;
    return "attached and removed";
});

// The runtime does not look for a field in base classes.
Check("Connection fields read", "True True Xrpl.Client.ConnectionManager Xrpl.Client.RequestManager", () =>
{
    Connection c = NewConnection();
    return $"{c.ws is null} {c.timer is null} {c.connectionManager.GetType()} {c.requestManager.GetType()}";
});

Check("Connection fields written", "None None 5", () =>
{
    Connection c = NewConnection();
    c.ws = WebSocketClient.Create(Url);
    c.timer = new System.Timers.Timer(5);
    c.connectionManager = new ConnectionManager();
    c.requestManager = new RequestManager();
    return $"{c.State()} {c.ws.State} {c.timer.Interval}";
});

Check("Connection field by reference", "True", () =>
{
    Connection c = NewConnection();
    ref ConnectionManager manager = ref c.connectionManager;
    manager = new ConnectionManager();
    return $"{ReferenceEquals(manager, c.connectionManager)}";
});

// When an attempt runs out of time the transport stops the timer that stands in the field. The attempt
// is held open by a listener that does not answer, so the timer can be replaced in between.
Check("a replaced timer is the one that is stopped", "started, replaced, disposed", () =>
{
    TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    Connection c = new Connection($"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", new ConnectionOptions
    {
        MaxReconnectAttempts = 1,
        ConnectionAttemptTimeout = TimeSpan.FromSeconds(3),
    });
    Task connect = c.Connect(CancellationToken.None);
    using TcpClient attempt = listener.AcceptTcpClient();
    if (c.timer is not { Enabled: true })
    {
        return "no timer of an attempt";
    }

    using ManualResetEventSlim disposed = new ManualResetEventSlim();
    System.Timers.Timer own = new System.Timers.Timer(TimeSpan.FromMinutes(10).TotalMilliseconds);
    own.Disposed += (_, _) => disposed.Set();
    c.timer = own;
    string result = disposed.Wait(TimeSpan.FromSeconds(30)) ? "started, replaced, disposed" : "the replaced timer was not touched";
    c.Disconnect().Wait(TimeSpan.FromSeconds(10));
    listener.Stop();
    FailureOf(connect);
    return result;
});

Check("a replaced requestManager is used", "RanToCompletion", () =>
{
    Connection c = NewConnection();
    RequestManager manager = new RequestManager();
    c.requestManager = manager;
    RequestManager.XrplRequest request = manager.CreateRequest(NewCommand("ping"), Timeout.InfiniteTimeSpan);
    c.OnMessage($"{{\"id\":\"{request.Id}\",\"status\":\"success\",\"type\":\"response\",\"result\":{{}}}}").Wait();
    request.Promise.Wait(TimeSpan.FromSeconds(10));
    return request.Promise.Status.ToString();
});

Check("Base64 through using static and through the class", "abceA==", () => Base64Decode(Base64Encode("abc")) + Connection.Base64Encode("x"));

Check("Connection properties", "ws://localhost:6006 ws://localhost:6006 Disconnected False 0 0 0 Xrpl.Client.Connection+ConnectionOptions", () =>
{
    Connection c = NewConnection();
    return $"{c.url} {c.GetUrl()} {c.CurrentConnectionState} {c.IsConnected()} {c.DroppedStreamMessages} {c.StaleSessionFramesDropped} {c.FallbackDispatchedStreamMessages} {c.config.GetType().FullName}";
});

Check("delegate to a method of Connection", "False " + Url, () =>
{
    Connection c = NewConnection();
    Func<bool> isConnected = c.IsConnected;
    Func<string> getUrl = c.GetUrl;
    return $"{isConnected()} {getUrl()}";
});

Check("expression tree over a property", Url, () =>
{
    Expression<Func<Connection, string>> expression = c => c.url;
    return expression.Compile()(NewConnection());
});

Check("expression tree over a field", "ConnectionManager True", () =>
{
    Expression<Func<Connection, ConnectionManager>> manager = c => c.connectionManager;
    Expression<Func<Connection, WebSocketClient>> socket = c => c.ws;
    Connection connection = NewConnection();
    return $"{manager.Compile()(connection).GetType().Name} {socket.Compile()(connection) is null}";
});

Check("expression tree over an option", "00:00:40", () =>
{
    Expression<Func<ConnectionOptions, TimeSpan>> expression = o => o.RequestTimeout;
    return expression.Compile()(new ConnectionOptions()).ToString();
});

Check("reflection by name", "True True True True Xrpl.Client.Connection+ConnectionOptions True True True", () =>
{
    Type t = typeof(Connection);
    return $"{t.GetEvent("OnError") != null} {t.GetField("ws") != null} {t.GetField("connectionManager") != null} {t.GetProperty("url") != null} "
           + $"{t.GetProperty("config").PropertyType.FullName} {t.GetMethod("IsConnected") != null} {t.GetMethod("Base64Encode") != null} "
           + $"{typeof(ConnectionOptions).GetProperty("RequestTimeout") != null}";
});

Check("types by the name of the assembly Xrpl", "Xrpl.Client.WebSocketClient Xrpl.Client.Exceptions.NotConnectedException Xrpl.Client.WebSocketClient", () =>
    $"{Type.GetType("Xrpl.Client.WebSocketClient, Xrpl")?.FullName} "
    + $"{Type.GetType("Xrpl.Client.Exceptions.NotConnectedException, Xrpl")?.FullName} "
    + $"{typeof(XrplClient).Assembly.GetType("Xrpl.Client.WebSocketClient")?.FullName}");

Check("options written as JSON", "{\"NetworkID\":7,\"feeCushion\":null,\"maxFeeXRP\":null,\"ApiVersion\":null,\"authorization\":null,\"headers\":{\"a\":\"b\"},\"AdminUser\":null,\"AdminPassword\":null,\"RequestTimeout\":\"00:00:40\",\"MaxRequestBytes\":1000000,\"ConnectionAttemptTimeout\":\"00:00:20\",\"ReconnectBaseDelay\":\"00:00:02\",\"ReconnectMaxDelay\":\"00:00:30\",\"MaxReconnectAttempts\":5,\"StopAfterMaxAttempts\":true,\"UseCustomPing\":true,\"UseCheckHealth\":false,\"HealthCheckInterval\":\"00:00:20\",\"InactivityTimeout\":\"00:01:00\",\"RequestPolicy\":1,\"ConnectionAcquisitionTimeout\":\"00:05:00\",\"StreamMessageQueueCapacity\":10000}", () =>
    JsonSerializer.Serialize(new XrplClient.ClientOptions { NetworkID = 7, headers = new Dictionary<string, string> { ["a"] = "b" } }));

Check("options read from JSON", "00:00:07 5 9 00:00:30", () =>
{
    XrplClient.ClientOptions options = JsonSerializer.Deserialize<XrplClient.ClientOptions>(
        "{\"RequestTimeout\":\"00:00:07\",\"MaxRequestBytes\":5,\"NetworkID\":9}");
    return $"{options.RequestTimeout} {options.MaxRequestBytes} {options.NetworkID} {options.ReconnectMaxDelay}";
});

Check("status written as JSON", "{\"Message\":\"m\",\"Severity\":0,\"Reconnect\":{\"CurrentAttempt\":1,\"MaxAttempts\":0,\"RemainingDelay\":\"00:00:00\"},\"ConnectionState\":0,\"StopReason\":4}", () =>
    JsonSerializer.Serialize(new ConnectionStatusInfo
    {
        Message = "m",
        Reconnect = new ReconnectInfo { CurrentAttempt = 1 },
        StopReason = ConnectionStopReason.ClosedPermanently,
    }));

Check("option properties in order", "NetworkID,feeCushion,maxFeeXRP,ApiVersion,authorization,headers,AdminUser,AdminPassword,RequestTimeout,MaxRequestBytes,ConnectionAttemptTimeout,ReconnectBaseDelay,ReconnectMaxDelay,MaxReconnectAttempts,StopAfterMaxAttempts,UseCustomPing,UseCheckHealth,HealthCheckInterval,InactivityTimeout,RequestPolicy,ConnectionAcquisitionTimeout,StreamMessageQueueCapacity", () => string.Join(",", typeof(XrplClient.ClientOptions).GetProperties().Select(p => p.Name)));

Check("config is the object of the caller", "True 5", () =>
{
    XrplClient.ClientOptions options = new XrplClient.ClientOptions { NetworkID = 5 };
    XrplClient client = new XrplClient(Url, options);
    return $"{ReferenceEquals(options, client.connection.config)} {((XrplClient.ClientOptions)client.connection.config).NetworkID}";
});

const string InvalidOptions = "InactivityTimeout (00:00:00) must be positive - a non-positive value would treat every connection as dead on the first health check.";

Check("invalid options in the constructor", InvalidOptions, () =>
{
    try
    {
        return new Connection(Url, new ConnectionOptions { InactivityTimeout = TimeSpan.Zero }).url;
    }
    catch (ArgumentException e)
    {
        return e.Message;
    }
});

Check("invalid options in ChangeServer", "Faulted System.ArgumentException " + InvalidOptions, () =>
{
    // The task holds the exception; the call itself does not throw.
    Task change = NewConnection().ChangeServer(Url, new ConnectionOptions { InactivityTimeout = TimeSpan.Zero });
    return $"{change.Status} {change.Exception?.InnerException?.GetType()} {change.Exception?.InnerException?.Message}";
});

Check("subclasses", "own optionsown requestsown describeFalseOnErrorws ws://localhost:9 MyOptions 77 own", () =>
{
    MyConnection c = new MyConnection();
    c.OnError += (_, _, _, _) => Task.CompletedTask;
    return $"{c.Describe()} {c.url} {c.config.GetType().Name} {c.config.MaxReconnectAttempts} {new MyManager().Own()}";
});

Check("exceptions caught by their base types", "N:The client is not connected to a server. Call Connect() first, or wait for the connection to be restored.;N:The client is not connected to a server. Call Connect() first, or wait for the connection to be restored.;N:m;N:h;S:Connectu;X:d;X:t;X:The request is 2 bytes, over the 1-byte limit (ConnectionOptions.MaxRequestBytes); xrpld closes the connection on a WebSocket message that large.;X:r;X:v;X:Not Found;X:f;", () =>
{
    StringBuilder caught = new StringBuilder();
    foreach (Exception exception in new Exception[]
             {
                 new NotConnectedException(),
                 new ClientDisconnectedException(),
                 new ReconnectExhaustedException("m", 1, 2),
                 new ConnectHandlerFailedException("h", 2),
                 new ConnectionSupersededException("s", ConnectionTransitionKind.Connect, "u"),
                 new DisconnectedException("d"),
                 new Xrpl.Client.Exceptions.TimeoutException("t"),
                 new RequestTooLargeException(2, 1),
                 new RippledException("r", new ErrorResponse()),
                 new ValidationException("v"),
                 new NotFoundException(),
                 new XRPLFaucetException("f"),
             })
    {
        try
        {
            throw exception;
        }
        catch (NotConnectedException e)
        {
            caught.Append($"N:{e.Message};");
        }
        catch (ConnectionSupersededException e)
        {
            caught.Append($"S:{e.Kind}{e.SupersededBy};");
        }
        catch (XrplException e)
        {
            caught.Append($"X:{e.Message};");
        }
    }

    return caught.ToString();
});

Check("RequestManager rejections", "n|all|Connection was intentionally closed.", () =>
{
    RequestManager manager = new RequestManager();
    RequestManager.XrplRequest rejected = manager.CreateRequest(NewCommand("x"), TimeSpan.FromSeconds(30), default, new AdminCredentials("u", "p"));
    manager.Reject(rejected.Id, new NotConnectedException("n"));
    RequestManager.XrplGRequest swept = manager.CreateGRequest<ServerInfo, ServerInfoRequest>(new ServerInfoRequest(), TimeSpan.FromSeconds(30));
    manager.RejectAll(new XrplException("all"));
    RequestManager.XrplRequest cancelled = manager.CreateRequest(NewCommand("x"), TimeSpan.FromSeconds(30));
    manager.RejectAllWithCancellation();
    manager.DeletePromise(Guid.NewGuid(), new TaskInfo());
    return $"{FailureOf(rejected.Promise)}|{FailureOf(swept.Promise)}|{FailureOf(cancelled.Promise)}";
});

Check("RequestManager.HandleResponse, text and bytes", "True error e - mm|True success|False success", () =>
{
    RequestManager manager = new RequestManager();
    RequestManager.XrplRequest failing = manager.CreateRequest(NewCommand("x"), TimeSpan.FromSeconds(30));
    (BaseResponse error, bool errorHandled) = manager.HandleResponse(
        $"{{\"id\":\"{failing.Id}\",\"status\":\"error\",\"error\":\"e\",\"error_message\":\"mm\"}}");
    RequestManager.XrplRequest request = manager.CreateRequest(NewCommand("x"), TimeSpan.FromSeconds(30));
    byte[] frame = Encoding.UTF8.GetBytes($"{{\"id\":\"{request.Id}\",\"status\":\"success\",\"result\":{{}}}}");
    (BaseResponse first, bool firstHandled) = manager.HandleResponse(frame);
    (BaseResponse second, bool secondHandled) = manager.HandleResponse(frame);
    return $"{errorHandled} {error.Status} {FailureOf(failing.Promise)}|{firstHandled} {first.Status}|{secondHandled} {second.Status}";
});

Check("RequestManager.Resolve with an envelope of the caller", "success", () =>
{
    RequestManager manager = new RequestManager();
    RequestManager.XrplRequest request = manager.CreateRequest(NewCommand("x"), TimeSpan.FromSeconds(30));
    manager.Resolve(request.Id, new BaseResponse { Status = "success" });
    return ((ResolvedResponse)request.Promise.Result).Envelope.Status;
});

Check("RequestManager timeouts", "Timeout for request 'slow' with id ID|Timeout must be positive or Timeout.InfiniteTimeSpan, but was 0.0s (Parameter 'timeout')", () =>
{
    RequestManager manager = new RequestManager();
    RequestManager.XrplRequest slow = manager.CreateRequest(NewCommand("slow"), TimeSpan.FromMilliseconds(30));
    string late = FailureOf(slow.Promise).Replace(slow.Id.ToString(), "ID");
    try
    {
        manager.CreateRequest(new Dictionary<string, object>(), TimeSpan.Zero);
        return late;
    }
    catch (ArgumentOutOfRangeException e)
    {
        return $"{late}|{e.Message}";
    }
});

// Frames given to a client that never connected: which events they raise, in which order, with what.
foreach ((string frame, string[] expected) in new (string, string[])[]
         {
             ("{\"type\":\"ledgerClosed\",\"ledger_index\":7}",
              ["ledger|7|40"]),
             ("{\"type\":\"ledgerClosed\",\"ledger_index\":8,\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"w\"}]}",
              ["warning|load|{\"type\":\"ledgerClosed\",\"ledger_index\":8,\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"w\"}]}", "warnings|1|{\"type\":\"ledgerClosed\",\"ledger_index\":8,\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"w\"}]}", "ledger|8|93", "error|error|streamHandlerError|handler|{\"type\":\"ledgerClosed\",\"ledger_index\":8,\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"w\"}]}"]),
             ("not json at all",
              ["error|error|badMessage|'not json at all' is an invalid JSON literal. Expected the literal 'null'. Path: $ | LineNumber: 0 | BytePositionInLine: 1.|not json at all"]),
             (null,
              ["error|error|badMessage|The input does not contain any JSON tokens. Expected the input to start with a valid JSON token, when isFinalBlock is true. Path: $ | LineNumber: 0 | BytePositionInLine: 0.|"]),
             ("null",
              ["error|error|streamHandlerError|Object reference not set to an instance of an object.|null"]),
             ("{\"id\":5,\"type\":\"ledgerClosed\",\"ledger_index\":9}",
              ["ledger|9|47"]),
             ("{\"id\":\"x\",\"status\":5555555}",
              ["error|error|badMessage|The JSON value could not be converted to System.String. Path: $.status | LineNumber: 0 | BytePositionInLine: 26.|{\"id\":\"x\",\"status\":5555555}"]),
             ("{\"id\":\"ID\",\"status\":\"success\",\"warning\":\"load\",\"warnings\":[{\"id\":2,\"message\":\"w\"}],\"result\":{\"a\":1}}",
              ["warning|load|{\"id\":\"ID\",\"status\":\"success\",\"warning\":\"load\",\"warnings\":[{\"id\":2,\"message\":\"w\"}],\"result\":{\"a\":1}}", "warnings|1|{\"id\":\"ID\",\"status\":\"success\",\"warning\":\"load\",\"warnings\":[{\"id\":2,\"message\":\"w\"}],\"result\":{\"a\":1}}"]),
             ("{\"type\":\"error\",\"error\":\"e\",\"error_message\":\"m\",\"error_code\":4}",
              ["error|e|m|4|Xrpl.Models.Subscriptions.ErrorResponse"]),
             ("{ \"id\" : null, \"type\":\"serverStatus\"}",
              []),
         })
{
    Check($"frame {frame ?? "(null)"}", string.Join(" -> ", expected), () => string.Join(" -> ", EventsOf(frame, expected.Length)));
}

Check("request without a connection", "Xrpl.Client.Exceptions.NotConnectingException No connection attempt in progress. Call Connect() first.", () =>
{
    Task request = NewConnection().Request(NewCommand("x"));
    string message = FailureOf(request);
    return $"{request.Exception.InnerException.GetType()} {message}";
});

Check("connecting to nothing", "ReconnectExhaustedException ReconnectExhausted", () =>
{
    Connection c = new Connection("ws://127.0.0.1:1", new ConnectionOptions { MaxReconnectAttempts = 1, ReconnectBaseDelay = TimeSpan.FromMilliseconds(10) });
    Task connect = c.Connect(CancellationToken.None);
    FailureOf(connect);
    ConnectionWaitOutcome outcome = c.WaitForConnectionOutcomeAsync(TimeSpan.FromSeconds(10)).Result;
    return $"{connect.Exception.InnerException.GetType().Name} {outcome}";
});

Check("helpers", "6162 ab False 2000-01-01T00:00:00.0000000+00:00 946684800 6 A A A A A A A A A A A A", () =>
    $"{"ab".ConvertStringToHex()} {"6162".FromHexString()} {HexStringHelper.IsValidHex("6g")} {DateTimeUtils.RippleEpoch:O} "
    + $"{DateTimeUtils.RippleEpochUnixSeconds} {XummExtension.CalculateChecksum(1, 5)} {RFC1751.KeyToRFC1751Mnemonic("00000000000000000000000000000000")}");

Check("wallet from text, given and default KDF", "r3GUvDcpYiRGb5vvThh1VxhyGG3MT3RiNj rfag3iaudEMjEPx2QiAL8qNw93dxSpd7QT", () =>
    $"{XrplWallet.FromNormalizedText("a b", kdf: TextWalletKdf.Pbkdf2).ClassicAddress} {XrplWallet.FromNormalizedText("a b").ClassicAddress}");

static string FailureOf(Task task)
{
    try
    {
        return task.Wait(TimeSpan.FromSeconds(30)) ? "completed" : "pending";
    }
    catch (AggregateException e)
    {
        return e.InnerException.Message;
    }
}

List<string> EventsOf(string frame, int expected)
{
    Connection c = NewConnection();
    List<string> log = new List<string>();
    Task Log(string entry)
    {
        lock (log)
        {
            log.Add(entry);
        }

        return Task.CompletedTask;
    }

    c.OnError += (error, errorMessage, message, data) => Log($"error|{error}|{errorMessage}|{message}|{data}");
    c.OnWarning += (warning, message) => Log($"warning|{warning}|{message}");
    c.OnServerWarning += (warnings, message) => Log($"warnings|{warnings.Count}|{message}");
    c.OnLedgerClosed += ledger =>
    {
        Log($"ledger|{ledger.LedgerIndex}|{ledger.Raw.Length}");
        return ledger.LedgerIndex == 8 ? throw new InvalidOperationException("handler") : Task.CompletedTask;
    };

    RequestManager.XrplRequest request = c.requestManager.CreateRequest(NewCommand("x"), Timeout.InfiniteTimeSpan);
    c.OnMessage(frame?.Replace("ID", request.Id.ToString())).Wait();

    // Events are raised on other threads. The last pause is for one too many.
    Stopwatch clock = Stopwatch.StartNew();
    while (Count() < expected && clock.Elapsed < TimeSpan.FromSeconds(20))
    {
        Thread.Sleep(10);
    }

    Thread.Sleep(100);
    lock (log)
    {
        return log.Select(entry => entry.Replace(request.Id.ToString(), "ID")).ToList();
    }

    int Count()
    {
        lock (log)
        {
            return log.Count;
        }
    }
}

// Which files were really loaded; the script compares these hashes with the repository's build.
foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()
             .Where(a => a.GetName().Name.StartsWith("Xrpl", StringComparison.Ordinal))
             .OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
{
    string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))).ToLowerInvariant();
    string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    Console.WriteLine($"assembly {assembly.GetName().Name} {hash} {version}");
}

Console.WriteLine(failures == 0 ? "all checks passed" : $"{failures} check(s) failed");
return failures == 0 ? 0 : 1;

sealed class MyOptions : ConnectionOptions
{
    public MyOptions()
    {
        MaxReconnectAttempts = 77;
    }
}

// Members with names a base class could want for its own: the ones here have to stay in effect.
class MyConnection : Connection
{
    public MyConnection() : base("ws://localhost:9", new MyOptions())
    {
    }

    protected string Options => "own options";

    protected string Requests => "own requests";

    public Task RaiseErrorAsync(string error, string errorMessage, string message, object data) =>
        throw new InvalidOperationException("must not be called");

    public string DescribeError(Exception error) => "own describe";

    public string Describe() => Options + Requests + DescribeError(new Exception()) + IsConnected() + nameof(OnError) + nameof(ws);
}

class MyManager : RequestManager
{
    public string Own()
    {
        RejectAll(new Exception());
        return "own";
    }
}
