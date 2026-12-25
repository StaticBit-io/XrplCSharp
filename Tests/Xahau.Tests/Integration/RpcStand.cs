using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;

namespace Xahau.Tests.Integration
{
    /// <summary>What the tests of the RPC methods share.</summary>
    internal static class RpcStand
    {
        internal const string Genesis = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        internal static TimeSpan Limit => TimeSpan.FromSeconds(60);

        /// <summary>Seconds since 2000-01-01T00:00:00Z, as the ledger counts them.</summary>
        internal static long LedgerNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 946_684_800;

        internal static async Task<XahauClient> ConnectAsync()
        {
            XahauClient client = new(XahauStand.WebSocketUrl.ToString(), XahauNetwork.Mainnet);
            await client.Connect().WaitAsync(Limit);
            return client;
        }

        /// <summary>Sends a request and reads its result once more in strict mode, which has to know every member.</summary>
        internal static async Task<XahauResponse<T>> CallAsync<T>(IXahauClient client, XahauRequest request)
        {
            XahauResponse<T> response = await client.Request<T>(request).WaitAsync(Limit);
            AssertKnown(response);
            return response;
        }

        internal static void AssertKnown<T>(XahauResponse<T> response)
        {
            List<string> unknown = new();
            JsonSerializer.Deserialize<T>(response.Raw.ToString(), XahauJsonOptions.CreateStrict(unknown));
            Assert.AreEqual(0, unknown.Count, string.Join("\n", unknown.Take(20)) + "\n" + response.Raw);
        }

        /// <summary>Submits a transaction that has to succeed; gives the node's answer.</summary>
        internal static async Task<JsonNode> SubmitAsync(TestAccount sender, string type, JsonObject fields)
        {
            fields["TransactionType"] = type;
            fields["Account"] = sender.Address;
            JsonNode result = await XahauStand.SubmitAsync(fields, sender.Secret);
            Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>(), result.ToJsonString());
            return result;
        }

        internal static uint SequenceOf(JsonNode submitted) => submitted["tx_json"]!["Sequence"]!.GetValue<uint>();

        internal static string HashOf(JsonNode submitted) => submitted["tx_json"]!["hash"]!.GetValue<string>();

        internal static string Hex(string text) => Convert.ToHexString(Encoding.UTF8.GetBytes(text));

        internal static JsonObject Issued(string value, TestAccount issuer)
            => new() { ["currency"] = "USD", ["issuer"] = issuer.Address, ["value"] = value };

        /// <summary>An issuer and a holder with a line of 100 USD and a balance of 10.</summary>
        internal static async Task<(TestAccount Issuer, TestAccount Holder)> IssuedAsync()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await SubmitAsync(accounts[1], "TrustSet", new JsonObject { ["LimitAmount"] = Issued("100", accounts[0]) });
            await SubmitAsync(accounts[0], "Payment", new JsonObject
            {
                ["Destination"] = accounts[1].Address,
                ["Amount"] = Issued("10", accounts[0]),
            });
            return (accounts[0], accounts[1]);
        }

        internal static async Task<string> PublicKeyAsync(TestAccount account)
        {
            JsonObject wallet = await XahauStand.CallAsync(
                "wallet_propose", new JsonObject { ["seed"] = account.Secret, ["key_type"] = "secp256k1" });
            return wallet["public_key_hex"]!.GetValue<string>();
        }

        /// <summary>Opens a channel of 1 XAH and gives its id.</summary>
        internal static async Task<string> OpenChannelAsync(TestAccount source, TestAccount destination)
        {
            JsonNode created = await SubmitAsync(source, "PaymentChannelCreate", new JsonObject
            {
                ["Destination"] = destination.Address,
                ["Amount"] = "1000000",
                ["SettleDelay"] = 100,
                ["PublicKey"] = await PublicKeyAsync(source),
            });
            return Utils.LedgerIds.PayChannel(source.Address, destination.Address, SequenceOf(created));
        }
    }
}
