using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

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

        /// <summary>Emits the transaction described by its parameter <c>T</c>.</summary>
        internal static readonly HookFixture Emit = new HookFixture("emit");

        /// <summary>Writes into the namespace of the account in its parameter <c>A</c>.</summary>
        internal static readonly HookFixture Foreign = new HookFixture("foreign");

        /// <summary>Writes a state entry of as many bytes as its parameter <c>L</c> says.</summary>
        internal static readonly HookFixture Big = new HookFixture("big");

        /// <summary>Asks <c>sto_validate</c> about its parameter <c>V</c>.</summary>
        internal static readonly HookFixture Sto = new HookFixture("sto");

        /// <summary>Divides 2 by its parameter <c>D</c> with <c>float_divide</c>.</summary>
        internal static readonly HookFixture Divide = new HookFixture("divide");

        /// <summary>Draws a die of six sides.</summary>
        internal static readonly HookFixture Dice = new HookFixture("dice");

        /// <summary>Returns without <c>accept</c> or <c>rollback</c>.</summary>
        internal static readonly HookFixture Silent = new HookFixture("silent");

        /// <summary>Accepts from inside 32 nested blocks.</summary>
        internal static readonly HookFixture Nested32 = new HookFixture("nested32");

        /// <summary>Accepts from inside 33 nested blocks.</summary>
        internal static readonly HookFixture Nested33 = new HookFixture("nested33");

        /// <summary>Writes a new state entry for each transaction, under its id; it reads no parameter.</summary>
        internal static readonly HookFixture Count = new HookFixture("count");

        private const string RejectText = "refused by test hook";

        private HookFixture(string name)
        {
            Name = name;
            Code = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Hooks", $"{name}.wasm"));
        }

        private HookFixture(string name, byte[] code)
        {
            Name = name;
            Code = code;
        }

        /// <summary>
        /// <see cref="Reject"/> with another text of the same length, and with that another hash: a case that needs a
        /// <c>HookDefinition</c> with triggers of its own, which the first to create a code decides.
        /// </summary>
        /// <param name="text">The text of its refusal, as long as that of <see cref="Reject"/>.</param>
        internal static HookFixture RejectAs(string text)
        {
            Assert.AreEqual(RejectText.Length, text.Length, text);
            byte[] code = (byte[])Reject.Code.Clone();
            int at = code.AsSpan().IndexOf(Encoding.ASCII.GetBytes(RejectText));
            Assert.IsTrue(at >= 0, "reject.wasm has its text");
            Encoding.ASCII.GetBytes(text).CopyTo(code, at);
            return new HookFixture(text, code);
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
        /// <param name="collect">
        /// Whether the hook has <c>hsfCOLLECT</c>. The flags are always sent, so it does not take those of a definition that
        /// another test made.
        /// </param>
        /// <exception cref="InvalidOperationException">The hook was not installed.</exception>
        internal static async Task InstallAsync(string account, string secret, HookFixture hook, bool collect = false)
        {
            await InstallAsync(
                account, secret,
                Create(hook, HookMask.RunOnAllExcept(XahauTransactionType.SetHook), collect));
        }

        /// <summary>The operation that creates one of the hooks, or installs it where the ledger has its code.</summary>
        internal static SetHookEntry Create(
            HookFixture hook, HookTriggers triggers, bool collect = false, IReadOnlyList<HookGrant>? grants = null)
            => HookOperation.Create(
                hook.Code, HookNamespace.Parse(Namespace), triggers, grants: grants, collect: collect);

        /// <summary>Puts the hooks on the positions of an account from the first on, and waits for the ledger.</summary>
        /// <exception cref="InvalidOperationException">They were not installed.</exception>
        internal static async Task InstallAsync(string account, string secret, params SetHookEntry[] hooks)
        {
            SetHook setHook = new() { Account = account, Hooks = hooks };
            // The node signs: several test classes have only the seed of an account.
            JsonNode result = await XahauStand.SubmitAsync(setHook.ToJson(), secret);

            string engineResult = result["engine_result"]!.GetValue<string>();
            if (engineResult != "tesSUCCESS")
                throw new InvalidOperationException($"Installing hooks gave {engineResult}: {result.ToJsonString()}");
        }

        /// <summary>The key of the state entry with a number.</summary>
        internal static byte[] Key(int number) => new[] { (byte)(number >> 8), (byte)number };

        /// <summary>
        /// Has <see cref="HookFixture.State"/> on an account write entries 1 to <paramref name="count"/>: one payment for
        /// each, sent one after another with their own sequence numbers, so that they share ledgers instead of waiting for
        /// one each.
        /// </summary>
        /// <param name="sender">Who pays one drop each time.</param>
        /// <param name="hooked">The account with the hook.</param>
        /// <param name="count">How many entries.</param>
        /// <param name="limit">How long to wait for the last payment.</param>
        internal static async Task WriteStateAsync(TestAccount sender, TestAccount hooked, int count, TimeSpan limit)
        {
            uint sequence = (await XahauStand.AccountAsync(sender.Address))["Sequence"]!.GetValue<uint>();
            string last = "";
            for (int number = 1; number <= count; number++)
            {
                JsonObject answer = await XahauStand.CallAsync("submit", new JsonObject
                {
                    ["secret"] = sender.Secret,
                    ["tx_json"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = sender.Address,
                        ["Destination"] = hooked.Address,
                        ["Amount"] = "1",
                        ["Sequence"] = sequence++,
                        ["HookParameters"] = StateKey(Key(number)),
                    },
                });
                Assert.AreEqual("tesSUCCESS", answer["engine_result"]?.GetValue<string>(), answer.ToJsonString());
                last = answer["tx_json"]!["hash"]!.GetValue<string>();
            }

            DateTimeOffset deadline = DateTimeOffset.UtcNow + limit;
            while ((await XahauStand.CallAsync("tx", new JsonObject { ["transaction"] = last }))["validated"]
                ?.GetValue<bool>() != true)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "the last payment was not validated in time");
                await Task.Delay(500);
            }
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
