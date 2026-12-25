using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Xahau.Tests.Integration
{
    /// <summary>A hook of <c>Fixtures/Hooks</c>. What each does is in the README there.</summary>
    internal sealed class HookFixture
    {
        /// <summary>Accepts every transaction.</summary>
        internal static readonly HookFixture Accept = new HookFixture("accept");

        /// <summary>Refuses every transaction with the text <c>refused by test hook</c>.</summary>
        internal static readonly HookFixture Reject = new HookFixture("reject");

        /// <summary>
        /// Writes one state entry per transaction, under the key in its parameter <c>K</c>, and refuses a transaction
        /// without one. <see cref="HookFixtures.StateKey"/> makes the parameter.
        /// </summary>
        internal static readonly HookFixture State = new HookFixture("state");

        private HookFixture(string name)
        {
            Name = name;
            Code = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Hooks", $"{name}.wasm"));
        }

        internal string Name { get; }

        /// <summary>The WebAssembly module.</summary>
        internal byte[] Code { get; }
    }

    /// <summary>Puts the test hooks on accounts of the stand.</summary>
    internal static class HookFixtures
    {
        /// <summary>The namespace of every hook installed here.</summary>
        internal const string Namespace = "7E57000000000000000000000000000000000000000000000000000000000001";

        /// <summary>
        /// Installs a hook as the first of an account and waits until the ledger is validated. The hook runs on every
        /// transaction the account sends or receives, except <c>SetHook</c>.
        /// </summary>
        /// <param name="account">The account, without a hook so far. The hook adds to its reserve.</param>
        /// <param name="secret">The secp256k1 seed of the account.</param>
        /// <param name="hook">The hook.</param>
        /// <param name="flags">
        /// The flags of the hook, such as <c>hsfCOLLECT</c>, or <c>null</c> to send none. The hook then takes those of the
        /// definition, which whoever installed the code first has set, in this run any other test.
        /// </param>
        /// <exception cref="InvalidOperationException">The hook was not installed.</exception>
        internal static async Task InstallAsync(string account, string secret, HookFixture hook, uint? flags = null)
        {
            JsonObject definition = new JsonObject
            {
                ["CreateCode"] = Convert.ToHexString(hook.Code),
                // A zero bit means "runs", but for SetHook, bit 22, it means "does not run".
                ["HookOn"] = new string('0', 64),
                ["HookNamespace"] = Namespace,
                ["HookApiVersion"] = 0,
            };
            if (flags is uint given)
                definition["Flags"] = given;
            JsonNode result = await XahauStand.SubmitAsync(
                new JsonObject
                {
                    ["TransactionType"] = "SetHook",
                    ["Account"] = account,
                    ["Hooks"] = new JsonArray(new JsonObject { ["Hook"] = definition }),
                },
                secret);

            string engineResult = result["engine_result"]!.GetValue<string>();
            if (engineResult != "tesSUCCESS")
                throw new InvalidOperationException($"Installing {hook.Name} gave {engineResult}: {result.ToJsonString()}");
        }

        /// <summary>The <c>HookParameters</c> of a transaction that has <see cref="HookFixture.State"/> write an entry.</summary>
        /// <param name="key">The key, 1 to 32 bytes. The entry holds the same bytes.</param>
        internal static JsonArray StateKey(byte[] key) => new JsonArray(new JsonObject
        {
            ["HookParameter"] = new JsonObject
            {
                ["HookParameterName"] = Convert.ToHexString("K"u8),
                ["HookParameterValue"] = Convert.ToHexString(key),
            },
        });
    }
}
