// Compiled against the published Xrpl package and run against this repository's assemblies
// without a rebuild, so every member used here is a binary contract: a member that was renamed,
// removed or changed its signature fails at JIT time with a Missing*/TypeLoad exception.
// Each check is its own lambda, so one broken member does not hide the others.
// No connection is opened.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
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
using Xrpl.Wallet;

const string Url = "ws://localhost:6006";
// The publicly documented genesis account of a standalone network.
const string Seed = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";
const string Destination = "rrrrrrrrrrrrrrrrrrrrBZbvji";

int failures = 0;

void Check(string name, Func<string> check)
{
    try
    {
        Console.WriteLine($"ok   {name}: {check()}");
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

Check("XrplClient with ClientOptions", () => $"{NewClient().connection.GetType().Name}");

Check("Connection.ConnectionOptions", () =>
{
    Connection.ConnectionOptions options = new Connection.ConnectionOptions { RequestTimeout = TimeSpan.FromSeconds(5) };
    return $"RequestTimeout={options.RequestTimeout.TotalSeconds}";
});

Check("OnLedgerClosed handler", () =>
{
    XrplClient client = NewClient();
    client.OnLedgerClosed += (LedgerStream ledger) => Task.CompletedTask;
    return "attached";
});

Check("XrplWallet.FromSeed and Sign", () =>
{
    XrplWallet wallet = XrplWallet.FromSeed(Seed);
    SignatureResult signed = wallet.Sign(NewPayment(wallet.ClassicAddress));
    return $"{wallet.ClassicAddress} hash={signed.Hash}";
});

Check("XrplBinaryCodec.Encode", () => XrplBinaryCodec.Encode((object)NewPayment(Destination)));

Check("RippledException", () =>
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

Check("Field.Account", () => Field.Account.Name);

Check("connection.ChangeServer (compiled, not run)", () =>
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

Check("connection.requestManager.CreateRequest", () =>
{
    Connection connection = NewClient().connection;
    RequestManager.XrplRequest request = connection.requestManager.CreateRequest(
        new Dictionary<string, object> { ["command"] = "ping" },
        Timeout.InfiniteTimeSpan);
    return request.Message;
});

Check("connection.connectionManager", () =>
{
    ConnectionManager manager = NewClient().connection.connectionManager;
    return manager.GetType().Name;
});

Check("connection.config", () => $"MaxRequestBytes={NewClient().connection.config.MaxRequestBytes}");

Check("RawJson.Deserialize<Payment>", () =>
{
    byte[] bytes = Encoding.UTF8.GetBytes(
        "{\"TransactionType\":\"Payment\",\"Destination\":\"" + Destination + "\"," +
        "\"Amount\":{\"currency\":\"USD\",\"issuer\":\"" + Destination + "\",\"value\":\"1.5\"}}");
    Payment payment = new RawJson(bytes, 0, bytes.Length).Deserialize<Payment>();
    return $"{payment.Amount.Value} {payment.Amount.CurrencyCode} of {payment.Amount.Issuer}";
});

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
