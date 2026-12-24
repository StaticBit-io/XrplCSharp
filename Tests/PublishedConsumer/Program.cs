// Compiled against the published Xrpl package and run against this repository's assemblies
// without a rebuild, so every member used here is a binary contract: a member that was renamed,
// removed or changed its signature fails at JIT time with a Missing*/TypeLoad exception.
// Each check is its own lambda, so one broken member does not hide the others, and its result must
// equal the one the published package gives: a member can keep its signature and change what it does.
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
// Taken from a run against the published package.
const string SignedExpected = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh hash=4685FE16D077BB9BA2058A40AD50536B13C8EBF2A668AA2C03FB507C8E7C46A4 blob=120000240000000161400000000000000168400000000000000C73210330E7FC9D56BB25D6893BA3F317AE5BCF33B3291BD63DB32654A313222F7FD020744730450221009BDF41FAE0338BC1DEC64B56ADD1152249746B6FDBD3C1F65E7B68230E4B36490220404E49CDEF4F93C918DA0D9CE3225346E557EC3CC96E5ADA6C70B43531B6BC5A8114B5F762798A53D543A014CAF8B297CFF8F2F937E883140000000000000000000000000000000000000001";
const string EncodedExpected = "120000240000000161400000000000000168400000000000000C8114000000000000000000000000000000000000000183140000000000000000000000000000000000000001";
const string RequestExpected = "{\"command\":\"ping\",\"id\":\"00000000-0000-0000-0000-000000000001\"}";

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
