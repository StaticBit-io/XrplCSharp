using System;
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

        private const uint FirstUsableLedger = 3;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

        /// <summary>The stand closes a ledger every 4 seconds, so this is far beyond any healthy wait.</summary>
        private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>
        /// Held while a payment from the genesis account is signed and submitted. The node takes the Sequence from the
        /// open ledger, so two payments signed at the same time would get the same one, and one of them would be lost.
        /// </summary>
        private static readonly SemaphoreSlim GenesisLock = new SemaphoreSlim(1, 1);

        private static readonly Lazy<Task> Ready = new Lazy<Task>(WaitForFirstUsableLedgerAsync);

        /// <summary>
        /// The admin JSON-RPC address, <c>http://localhost:5105</c> unless <c>XAHAU_TEST_NODE_URL</c> names another. It
        /// has to be an HTTP address: the WebSocket port does not answer JSON-RPC requests.
        /// </summary>
        internal static Uri Url { get; } = new Uri(
            Environment.GetEnvironmentVariable("XAHAU_TEST_NODE_URL") is { Length: > 0 } url ? url : "http://localhost:5105");

        /// <summary>Creates an account and waits until the ledger that funds it is validated.</summary>
        /// <remarks>Safe to call from test classes that run in parallel. Every call makes a new account.</remarks>
        /// <param name="drops">Balance of the new account. The reserve of an account is 1 XAH, 1000000 drops.</param>
        internal static async Task<TestAccount> FundAsync(ulong drops)
        {
            await Ready.Value;

            JsonObject wallet = Succeeded(
                "wallet_propose", await CallAsync("wallet_propose", new JsonObject { ["key_type"] = "secp256k1" }));
            TestAccount account = new TestAccount(
                wallet["account_id"]!.GetValue<string>(), wallet["master_seed"]!.GetValue<string>());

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
        /// <param name="tx">The transaction. The node adds Sequence, Fee, NetworkID and Flags where they are missing.</param>
        /// <param name="secret">The secp256k1 seed to sign with.</param>
        /// <returns>
        /// The node's answer to <c>submit</c>. If the transaction got into a ledger, <c>validated</c> is true,
        /// <c>engine_result</c> is the final result and <c>meta</c> and <c>ledger_index</c> are added. Otherwise
        /// <c>validated</c> is false and <c>engine_result</c> says why it was refused.
        /// </returns>
        /// <exception cref="InvalidOperationException">The node refused the request itself, before any transaction.</exception>
        /// <exception cref="TimeoutException">The node took the transaction, but no ledger with it was validated.</exception>
        internal static async Task<JsonNode> SubmitAsync(JsonObject tx, string secret)
        {
            await Ready.Value;
            return await WaitUntilValidatedAsync(await SignAndSubmitAsync(tx, secret));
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
                catch (HttpRequestException exception)
                {
                    // The node may still be starting.
                    last = exception.Message;
                }
                await Task.Delay(PollInterval);
            }
            throw new TimeoutException(
                $"The stand at {Url} did not validate ledger {FirstUsableLedger} within {WaitLimit}. Last answer: {last}");
        }

        private static JsonObject Succeeded(string method, JsonObject result)
            => result["status"]?.GetValue<string>() == "success"
                ? result
                : throw new InvalidOperationException($"{method} was refused: {result.ToJsonString()}");
    }
}
