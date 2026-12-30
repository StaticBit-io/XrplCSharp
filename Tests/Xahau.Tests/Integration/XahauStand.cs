using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Xahau.Tests.Integration
{
    /// <summary>An account of the stand and the seed the node signs with.</summary>
    internal sealed record TestAccount(string Address, string Secret);

    /// <summary>
    /// The standalone node of <c>.ci-config/docker-compose.xahau.yml</c>, over JSON-RPC. The node signs, so tests can send
    /// transactions this library has no model for yet.
    /// </summary>
    internal static class XahauStand
    {
        /// <summary>
        /// The account that holds all funds of the prepared ledger. Its seed is the publicly known "masterpassphrase"
        /// one, so it means something only on standalone nodes.
        /// </summary>
        private const string GenesisAddress = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string GenesisSecret = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";

        /// <summary>The container name in <c>.ci-config/docker-compose.xahau.yml</c>.</summary>
        private const string Container = "xahaud-service";

        private const uint FirstUsableLedger = 3;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

        /// <summary>The stand closes a ledger every 4 seconds, so this is far beyond any healthy wait.</summary>
        private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

        private static readonly TimeSpan LogLimit = TimeSpan.FromSeconds(30);

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>
        /// Held while a payment from the genesis account is signed and submitted. The node takes the Sequence from the
        /// open ledger, so two payments signed at the same time would get the same one, and one of them would be lost.
        /// </summary>
        private static readonly SemaphoreSlim GenesisLock = new SemaphoreSlim(1, 1);

        private static readonly Lazy<Task> Ready = new Lazy<Task>(WaitForFirstUsableLedgerAsync);

        /// <summary>
        /// The admin JSON-RPC address, <c>http://localhost:5105</c> unless <c>XAHAU_TEST_NODE_URL</c> names another. It
        /// has to be an HTTP address; for a WebSocket client there is <see cref="WebSocketUrl"/>.
        /// </summary>
        internal static Uri Url { get; } = Address("XAHAU_TEST_NODE_URL", "http://localhost:5105");

        /// <summary>
        /// The admin WebSocket address of the same node, <c>ws://localhost:6106</c> unless <c>XAHAU_TEST_NODE_WS_URL</c>
        /// names another.
        /// </summary>
        internal static Uri WebSocketUrl { get; } = Address("XAHAU_TEST_NODE_WS_URL", "ws://localhost:6106");

        /// <summary>Creates an account and waits until the ledger that funds it is validated.</summary>
        /// <remarks>Safe to call from test classes that run in parallel. Every call makes a new account.</remarks>
        /// <param name="drops">Balance of the new account. The reserve of an account is 1 XAH, 1000000 drops.</param>
        internal static async Task<TestAccount> FundAsync(ulong drops)
            => await FundAsync(drops, await NewAccountAsync());

        /// <summary>A new seed and its account, which is not funded.</summary>
        internal static async Task<TestAccount> NewAccountAsync()
        {
            await Ready.Value;

            JsonObject wallet = Succeeded(
                "wallet_propose", await CallAsync("wallet_propose", new JsonObject { ["key_type"] = "secp256k1" }));
            return new TestAccount(wallet["account_id"]!.GetValue<string>(), wallet["master_seed"]!.GetValue<string>());
        }

        /// <summary>The same for an account that has a seed already, such as one whose address was chosen.</summary>
        internal static async Task<TestAccount> FundAsync(ulong drops, TestAccount account)
        {
            await Ready.Value;

            JsonObject payment = new JsonObject
            {
                ["TransactionType"] = "Payment",
                ["Account"] = GenesisAddress,
                ["Destination"] = account.Address,
                ["Amount"] = drops.ToString(),
            };

            JsonObject submitted;
            await GenesisLock.WaitAsync();
            try
            {
                submitted = await SignAndSubmitAsync(payment, GenesisSecret);
            }
            finally
            {
                GenesisLock.Release();
            }

            // Outside the lock, so that accounts asked for at the same time share a ledger.
            JsonNode result = await WaitUntilValidatedAsync(submitted);
            string engineResult = result["engine_result"]!.GetValue<string>();
            if (engineResult != "tesSUCCESS")
                throw new InvalidOperationException($"Funding {account.Address} gave {engineResult}: {result.ToJsonString()}");
            return account;
        }

        /// <summary>Has the node fill in, sign and submit a transaction, and waits for its ledger.</summary>
        /// <remarks>
        /// <para>
        /// A refusal is not always final. The node keeps what it was given for five ledgers and tries it again in each, so
        /// a transaction refused with a <c>ter</c>, <c>tef</c> or <c>tel</c> code can still be applied once its obstacle is
        /// gone. A test that removes the obstacle must allow for that. A <c>tem</c> code is final. The <c>fail_hard</c>
        /// option of the node would prevent the retry, but it also keeps every <c>tec</c> result out of the ledger and
        /// turns queueing into a refusal, so it is not used.
        /// </para>
        /// <para>
        /// Calls for the same sender must not run in parallel, unless each sets its own <c>Sequence</c>: the node would
        /// give them the same one. Calls for different senders may.
        /// </para>
        /// </remarks>
        /// <param name="tx">The transaction. The node adds Sequence, Fee, NetworkID and Flags where they are missing.</param>
        /// <param name="secret">The secp256k1 seed to sign with.</param>
        /// <returns>
        /// The node's answer to <c>submit</c>. If the transaction got into a ledger, <c>validated</c> is true,
        /// <c>engine_result</c> is the final result and <c>meta</c> and <c>ledger_index</c> are added. Otherwise
        /// <c>validated</c> is false and <c>engine_result</c> says why it was refused; see the remarks.
        /// </returns>
        /// <exception cref="InvalidOperationException">The node refused the request itself, before any transaction.</exception>
        /// <exception cref="TimeoutException">The node took the transaction, but no ledger with it was validated.</exception>
        internal static async Task<JsonNode> SubmitAsync(JsonObject tx, string secret)
        {
            await Ready.Value;
            return await WaitUntilValidatedAsync(await SignAndSubmitAsync(tx, secret));
        }

        /// <summary>Submits a transaction that is signed already, and waits for its ledger.</summary>
        /// <param name="blob">Its bytes in hex.</param>
        /// <returns>What <see cref="SubmitAsync"/> returns.</returns>
        internal static async Task<JsonNode> SubmitBlobAsync(string blob)
        {
            await Ready.Value;
            return await WaitUntilValidatedAsync(
                Succeeded("submit", await CallAsync("submit", new JsonObject { ["tx_blob"] = blob })));
        }

        /// <summary>Calls a method of the node and returns its <c>result</c>, which may be an error.</summary>
        internal static async Task<JsonObject> CallAsync(string method, JsonObject parameters)
        {
            JsonObject request = new JsonObject { ["method"] = method, ["params"] = new JsonArray(parameters) };
            using StringContent content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await Http.PostAsync(Url, content);
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{method} gave HTTP {(int)response.StatusCode}: {body}");

            return JsonNode.Parse(body)?["result"]?.AsObject()
                ?? throw new InvalidOperationException($"The answer to {method} has no result: {body}");
        }

        /// <summary>The root of an account in the last validated ledger.</summary>
        internal static async Task<JsonNode> AccountAsync(string address)
        {
            JsonObject parameters = new JsonObject { ["account"] = address, ["ledger_index"] = "validated" };
            return Succeeded("account_info", await CallAsync("account_info", parameters))["account_data"]!;
        }

        /// <summary>
        /// The lines of the node's log that contain a text, such as the hash of a transaction. Many checks of the node
        /// share one result code, and only its log says which of them failed.
        /// </summary>
        /// <returns>The lines, or <c>null</c> if <c>XAHAU_TEST_NODE_URL</c> names a node, whose log is out of reach.</returns>
        /// <exception cref="InvalidOperationException">The log of the stand's container cannot be read, or there is no <c>docker</c>.</exception>
        /// <exception cref="TimeoutException">Reading the log took longer than 30 seconds.</exception>
        internal static async Task<string?> LogAsync(string text)
        {
            if (Environment.GetEnvironmentVariable("XAHAU_TEST_NODE_URL") is { Length: > 0 })
                return null;

            (int exitCode, string lines, string problem) = await RunAsync(
                "docker", ["exec", Container, "grep", "-F", "--", text, "/var/lib/xahaud/debug.log"], LogLimit);
            // 1 is grep's answer for no such line, but also docker's for a container that is not there.
            return exitCode is 0 or 1 && problem.Length == 0
                ? lines
                : throw new InvalidOperationException($"Reading the log of {Container} gave {exitCode}: {problem}");
        }

        /// <summary>Runs a program that reads the log and gives its exit code and what it wrote.</summary>
        /// <param name="program">The program, found through PATH.</param>
        /// <param name="arguments">Its arguments.</param>
        /// <param name="limit">How long it may take. After that it is killed with everything it started.</param>
        /// <exception cref="InvalidOperationException">The program cannot be started.</exception>
        /// <exception cref="TimeoutException">The program took longer than the limit.</exception>
        internal static async Task<(int ExitCode, string Output, string Error)> RunAsync(
            string program, string[] arguments, TimeSpan limit)
        {
            ProcessStartInfo start = new ProcessStartInfo(program, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Start(start);
            using CancellationTokenSource timeout = new CancellationTokenSource(limit);
            try
            {
                // Both at once: a program blocks when nobody empties one of its pipes.
                string[] texts = await Task.WhenAll(
                    process.StandardOutput.ReadToEndAsync(timeout.Token), process.StandardError.ReadToEndAsync(timeout.Token));
                await process.WaitForExitAsync(timeout.Token);
                return (process.ExitCode, texts[0], texts[1]);
            }
            catch (OperationCanceledException exception)
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException(
                    $"Reading the log of {Container} with '{program}' did not finish within {limit}.", exception);
            }
        }

        private static Process Start(ProcessStartInfo start)
        {
            try
            {
                return Process.Start(start)!;
            }
            catch (Win32Exception exception)
            {
                throw new InvalidOperationException(
                    $"'{start.FileName}' cannot be started, and it is needed to read the log of {Container}. For a node "
                    + $"without that container set XAHAU_TEST_NODE_URL, which skips the log: {exception.Message}",
                    exception);
            }
        }

        private static async Task<JsonObject> SignAndSubmitAsync(JsonObject tx, string secret)
        {
            // A copy: a node of a JSON tree has one parent, and the caller may want to send its object again.
            JsonObject parameters = new JsonObject { ["secret"] = secret, ["tx_json"] = tx.DeepClone() };
            return Succeeded("submit", await CallAsync("submit", parameters));
        }

        private static async Task<JsonNode> WaitUntilValidatedAsync(JsonObject submitted)
        {
            submitted["validated"] = false;
            if (!CanReachALedger(submitted["engine_result"]!.GetValue<string>()))
                return submitted;

            string hash = submitted["tx_json"]!["hash"]!.GetValue<string>();
            DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
            while (DateTimeOffset.UtcNow < deadline)
            {
                JsonObject found = await CallAsync("tx", new JsonObject { ["transaction"] = hash });
                if (found["validated"]?.GetValue<bool>() == true)
                {
                    submitted["validated"] = true;
                    submitted["engine_result"] = found["meta"]!["TransactionResult"]!.GetValue<string>();
                    submitted["ledger_index"] = found["ledger_index"]!.DeepClone();
                    submitted["meta"] = found["meta"]!.DeepClone();
                    // These describe the preliminary result, which the final one may differ from.
                    submitted.Remove("engine_result_code");
                    submitted.Remove("engine_result_message");
                    return submitted;
                }
                await Task.Delay(PollInterval);
            }
            throw new TimeoutException($"Transaction {hash} was not validated within {WaitLimit}: {submitted.ToJsonString()}");
        }

        /// <summary>
        /// Told from the code, because an answer to a request the node signs itself has no <c>applied</c> or <c>queued</c>.
        /// </summary>
        private static bool CanReachALedger(string engineResult)
            => engineResult.StartsWith("tes", StringComparison.Ordinal)
                || engineResult.StartsWith("tec", StringComparison.Ordinal)
                || engineResult == "terQUEUED";

        /// <summary>
        /// The first ledger is dated 0, the start of the network's epoch, and an account takes its first Sequence from the
        /// date of the parent ledger. So accounts created in ledger 2 would differ from those of any other ledger.
        /// </summary>
        private static async Task WaitForFirstUsableLedgerAsync()
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
            string last = "no answer";
            while (DateTimeOffset.UtcNow < deadline)
            {
                try
                {
                    JsonObject info = await CallAsync("server_info", new JsonObject());
                    last = info.ToJsonString();
                    if (info["info"]?["validated_ledger"]?["seq"]?.GetValue<uint>() >= FirstUsableLedger)
                        return;
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
                {
                    // The node may still be starting. HttpClient reports its own timeout as a cancellation.
                    last = exception.Message;
                }
                await Task.Delay(PollInterval);
            }
            throw new TimeoutException(
                $"The stand at {Url} did not validate ledger {FirstUsableLedger} within {WaitLimit}. Last answer: {last}");
        }

        private static Uri Address(string variable, string standard)
            => new Uri(Environment.GetEnvironmentVariable(variable) is { Length: > 0 } url ? url : standard);

        private static JsonObject Succeeded(string method, JsonObject result)
            => result["status"]?.GetValue<string>() == "success"
                ? result
                : throw new InvalidOperationException($"{method} was refused: {result.ToJsonString()}");
    }
}
