using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using static Xahau.Tests.Integration.RequestStand;
using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// <c>SetHook</c> made with the library, read back from the ledger. The definition of code is shared by every account of the
    /// stand that has it, so a test whose result depends on the defaults of a definition makes code of its own.
    /// </summary>
    [TestClass]
    public class TestISetHook
    {
        private static readonly HookMask Payments = HookMask.RunOn(XahauTransactionType.Payment);
        private static readonly HookMask Invokes = HookMask.RunOn(XahauTransactionType.Invoke);

        /// <summary>A hook that refuses everything, with code that nobody else has: its message ends in four letters of chance.</summary>
        private static byte[] OwnRejectCode()
        {
            byte[] code = (byte[])HookFixture.Reject.Code.Clone();
            int at = code.AsSpan().IndexOf("test"u8);
            Assert.IsTrue(at > 0, "the message of reject.wasm");
            for (int i = 0; i < 4; i++)
                code[at + i] = (byte)('a' + RandomNumberGenerator.GetInt32(26));
            return code;
        }

        private static HookNamespace OwnNamespace() => HookNamespace.FromTextSha256(Guid.NewGuid().ToString());

        private static async Task<Party> FundAsync(ulong drops)
            => new(await XahauStand.FundAsync(drops));

        private static SetHook Set(Party party, params SetHookEntry[] hooks) => new() { Account = party.Address, Hooks = hooks };

        private static Payment Pay(Party from, Party to)
            => new() { Account = from.Address, Destination = to.Address, Amount = XahauAmount.Native(1) };

        /// <summary>The hook positions of an account as <c>account_info</c> has them: what is in effect.</summary>
        private static async Task<InstalledHook[]> HooksAsync(IXahauClient client, Party party)
        {
            AccountInfoResponse info = (await CallAsync<AccountInfoResponse>(client, new AccountInfoRequest
            {
                Account = party.Address,
                Ledger = XahauLedgerSpecifier.Validated,
                Hooks = true,
            })).Result;
            InstalledHook[] hooks = new InstalledHook[10];
            for (int i = 0; i < hooks.Length; i++)
                hooks[i] = i < (info.Hooks?.Count ?? 0) ? info.Hooks![i] : new InstalledHook();
            return hooks;
        }

        private static Task<HookDefinitionEntry?> DefinitionAsync(IXahauClient client, byte[] code)
            => EntryAsync<HookDefinitionEntry>(client, XahauLedgerEntrySelector.HookDefinition(HookHashes.OfCode(code)));

        /// <summary>A transaction that the node signs, for what the wallet of the library refuses to sign.</summary>
        private static async Task RefusedByNodeAsync(TestAccount account, JsonObject hook, string expected)
        {
            JsonNode answer = await XahauStand.SubmitAsync(
                new JsonObject
                {
                    ["TransactionType"] = "SetHook",
                    ["Account"] = account.Address,
                    ["Hooks"] = new JsonArray(new JsonObject { ["Hook"] = hook }),
                },
                account.Secret);
            Assert.AreEqual(expected, answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        [TestMethod]
        public async Task TestIHookHash_IsThatOfTheNodeAndTheCodeCheckIsThatOfTheNode()
        {
            using Party owner = await FundAsync(100_000_000);
            await using XahauClient client = await ConnectAsync();
            HookFixture[] fixtures = { HookFixture.Accept, HookFixture.Reject, HookFixture.State };
            foreach (HookFixture fixture in fixtures)
                Assert.AreEqual(true, (await client.ValidateHookAsync(fixture.Code).WaitAsync(Limit)).Valid, fixture.Name);
            // The magic alone passes the wallet, and no more: the node has the real check.
            Assert.AreEqual(false, (await client.ValidateHookAsync([0, 0x61, 0x73, 0x6D, 1, 0, 0, 0]).WaitAsync(Limit)).Valid);

            // On nothing, so that none of them can get in the way.
            await SendAsync(client, owner, Set(owner, fixtures
                .Select(fixture => HookOperation.Create(fixture.Code, OwnNamespace(), HookMask.RunOn()))
                .ToArray()));

            InstalledHook[] hooks = await HooksAsync(client, owner);
            for (int i = 0; i < fixtures.Length; i++)
            {
                Assert.AreEqual(HookHashes.OfCode(fixtures[i].Code), hooks[i].HookHash, fixtures[i].Name);
                Assert.AreEqual(
                    Convert.ToHexString(fixtures[i].Code), (await DefinitionAsync(client, fixtures[i].Code))!.CreateCode);
            }
            Assert.IsTrue(hooks[3].IsEmpty);
        }

        [TestMethod]
        public async Task TestIMask_RunsTheHookForItsTypesOnly()
        {
            using Party hooked = await FundAsync(100_000_000);
            using Party other = await FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();

            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(code, OwnNamespace(), Payments)));

            Assert.AreEqual(Payments, HookMask.Parse((await DefinitionAsync(client, code))!.HookOn!));
            Assert.AreEqual(Payments, HookMask.Parse((await HooksAsync(client, hooked))[0].HookOn!));
            // Type 0 is in the mask, type 3 (AccountSet) is not.
            await SendAsync(client, hooked, Pay(hooked, other), "tecHOOK_REJECTED");
            await SendAsync(client, hooked, new AccountSet { Account = hooked.Address });

            // Invoke is type 99, beyond the first 64 bits.
            await SendAsync(client, hooked, Set(hooked, HookOperation.Update(collect: false, triggers: Invokes)));

            Assert.AreEqual(Invokes, HookMask.Parse((await HooksAsync(client, hooked))[0].HookOn!));
            await SendAsync(client, hooked, Pay(hooked, other));
            await SendAsync(client, hooked, new Invoke { Account = hooked.Address }, "tecHOOK_REJECTED");
        }

        [TestMethod]
        public async Task TestIDirections_HaveAMaskEachAndTheyDiffer()
        {
            TestAccount account = await XahauStand.FundAsync(100_000_000);
            using Party hooked = new(account);
            using Party other = await FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();
            HookNamespace space = OwnNamespace();

            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(
                code, space, HookTriggers.ByDirection(incoming: Payments, outgoing: HookMask.RunOn()))));

            HookDefinitionEntry definition = (await DefinitionAsync(client, code))!;
            Assert.IsNull(definition.HookOn);
            Assert.AreEqual(Payments, HookMask.Parse(definition.HookOnIncoming!));
            Assert.AreEqual(HookMask.RunOn(), HookMask.Parse(definition.HookOnOutgoing!));
            await SendAsync(client, hooked, Pay(hooked, other));
            await SendAsync(client, other, Pay(other, hooked), "tecHOOK_REJECTED");

            JsonObject equal = Creation(OwnRejectCode());
            equal["HookOnIncoming"] = Payments.ToString();
            equal["HookOnOutgoing"] = Payments.ToString();
            await RefusedByNodeAsync(account, equal, "temMALFORMED");
            JsonObject mixed = Creation(OwnRejectCode());
            mixed["HookOn"] = Payments.ToString();
            mixed["HookOnIncoming"] = Payments.ToString();
            mixed["HookOnOutgoing"] = Invokes.ToString();
            await RefusedByNodeAsync(account, mixed, "temMALFORMED");

            JsonObject Creation(byte[] wasm) => new()
            {
                ["CreateCode"] = Convert.ToHexString(wasm),
                ["HookNamespace"] = space.ToString(),
                ["HookApiVersion"] = 0,
                ["Flags"] = 1,
            };
        }

        [TestMethod]
        public async Task TestIPositions_AreChangedOneByOne()
        {
            using Party owner = await FundAsync(100_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] accept = HookFixture.Accept.Code;
            byte[] reject = OwnRejectCode();
            string acceptHash = HookHashes.OfCode(accept);
            string rejectHash = HookHashes.OfCode(reject);
            HookNamespace space = OwnNamespace();

            // Position 1 is not named.
            await SendAsync(client, owner, Set(owner, HookOperation.AtPositions(
                (0, HookOperation.Create(accept, space, HookMask.RunOn())),
                (2, HookOperation.Create(reject, space, HookMask.RunOn()))).ToArray()));
            InstalledHook[] hooks = await HooksAsync(client, owner);
            CollectionAssert.AreEqual(
                new[] { acceptHash, null, rejectHash }, hooks.Take(3).Select(hook => hook.HookHash).ToArray());

            // A position that has a hook needs replaceExisting.
            await SendAsync(client, owner, Set(owner, HookOperation.Install(rejectHash)), "tecREQUIRES_FLAG");

            // A list of one leaves the other positions alone.
            await SendAsync(client, owner, Set(owner, HookOperation.Install(rejectHash, replaceExisting: true)));
            hooks = await HooksAsync(client, owner);
            CollectionAssert.AreEqual(
                new[] { rejectHash, null, rejectHash }, hooks.Take(3).Select(hook => hook.HookHash).ToArray());

            await SendAsync(client, owner, Set(owner, HookOperation.AtPositions(
                (0, HookOperation.Delete()), (1, HookOperation.Install(rejectHash, HookMask.RunOn()))).ToArray()));
            hooks = await HooksAsync(client, owner);
            CollectionAssert.AreEqual(
                new[] { null, rejectHash, rejectHash }, hooks.Take(3).Select(hook => hook.HookHash).ToArray());

            // There is no hook at position 0 to change.
            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, canEmit: Payments)), "tecNO_ENTRY");

            // Every hook gone, the object and the definition that nobody else has are gone too.
            await SendAsync(client, owner, Set(owner, HookOperation.AtPositions(
                (1, HookOperation.Delete()), (2, HookOperation.Delete())).ToArray()));
            Assert.IsNull(await EntryAsync<HookEntry>(client, XahauLedgerEntrySelector.Hook(owner.Address)));
            Assert.IsNull(await DefinitionAsync(client, reject));
        }

        [TestMethod]
        public async Task TestIUpdate_MergesParametersReplacesGrantsAndDropsFlags()
        {
            TestAccount account = await XahauStand.FundAsync(100_000_000);
            using Party owner = new(account);
            using Party other = await FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();
            HookNamespace space = OwnNamespace();
            string granted = HookHashes.OfCode(HookFixture.State.Code);
            static HookParameter Named(string name, string? value = null)
                => new() { HookParameterName = name, HookParameterValue = value };

            await SendAsync(client, owner, Set(owner, HookOperation.Create(
                code, space, HookMask.RunOn(),
                parameters: [Named("50", "01")],
                grants: [new HookGrant { HookHash = granted }, new HookGrant { HookHash = granted, Authorize = other.Address }],
                canEmit: HookMask.MayEmit(XahauTransactionType.Payment, XahauTransactionType.Invoke))));

            InstalledHook hook = (await HooksAsync(client, owner))[0];
            Assert.AreEqual(space.ToString(), hook.HookNamespace);
            Assert.AreEqual(
                HookMask.MayEmit(XahauTransactionType.Payment, XahauTransactionType.Invoke), HookMask.Parse(hook.HookCanEmit!));
            Assert.AreEqual(0u, (hook.Flags ?? 0) & (uint)HookSetFlags.hsfCOLLECT);
            CollectionAssert.AreEquivalent(
                new string?[] { null, other.Address }, hook.HookGrants!.Select(grant => grant.Authorize).ToArray());

            await SendAsync(client, owner, Set(owner, HookOperation.Update(
                parameters: [Named("51", "02")], grants: [new HookGrant { HookHash = granted }], collect: true)));
            hook = (await HooksAsync(client, owner))[0];
            CollectionAssert.AreEquivalent(new[] { "50=01", "51=02" }, Parameters(hook));
            Assert.AreEqual(1, hook.HookGrants!.Count);
            Assert.AreEqual((uint)HookSetFlags.hsfCOLLECT, hook.Flags);

            // Without collect the flags of the installation are gone; a value of null takes the parameter away.
            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, parameters: [Named("51")])));
            hook = (await HooksAsync(client, owner))[0];
            CollectionAssert.AreEquivalent(new[] { "50=01" }, Parameters(hook));
            Assert.AreEqual(1, hook.HookGrants!.Count, "grants that are not named stay");
            Assert.AreEqual(0u, (hook.Flags ?? 0) & (uint)HookSetFlags.hsfCOLLECT);

            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, parameters: [Named("50", "03")], grants: [])));
            hook = (await HooksAsync(client, owner))[0];
            CollectionAssert.AreEquivalent(new[] { "50=03" }, Parameters(hook));
            Assert.AreEqual(0, hook.HookGrants?.Count ?? 0);

            // An empty list takes away what the account set, and the definition applies again.
            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, parameters: [])));
            CollectionAssert.AreEquivalent(new[] { "50=01" }, Parameters((await HooksAsync(client, owner))[0]));

            // An empty value blanks that of the definition, and null brings it back.
            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, parameters: [Named("50", "")])));
            Assert.IsFalse((await HooksAsync(client, owner))[0].HookParameters?.Any(
                parameter => parameter.HookParameterValue == "01") ?? false);
            await SendAsync(client, owner, Set(owner, HookOperation.Update(collect: false, parameters: [Named("50")])));
            CollectionAssert.AreEquivalent(new[] { "50=01" }, Parameters((await HooksAsync(client, owner))[0]));

            JsonObject toOneself = new()
            {
                ["HookGrants"] = new JsonArray(new JsonObject
                {
                    ["HookGrant"] = new JsonObject { ["HookHash"] = granted, ["Authorize"] = account.Address },
                }),
            };
            await RefusedByNodeAsync(account, toOneself, "temMALFORMED");

            static string[] Parameters(InstalledHook installed)
                => installed.HookParameters!
                    .Select(parameter => $"{parameter.HookParameterName}={parameter.HookParameterValue}")
                    .ToArray();
        }

        [TestMethod]
        public async Task TestIState_StaysWhenTheHookGoesUnlessItIsDeleted()
        {
            using Party hooked = await FundAsync(100_000_000);
            using Party sender = await FundAsync(100_000_000);
            await using XahauClient client = await ConnectAsync();
            HookNamespace space = OwnNamespace();
            byte[] state = HookFixture.State.Code;
            string key = new string('0', 62) + "07";
            Task<HookStateEntry?> StateAsync()
                => EntryAsync<HookStateEntry>(client, XahauLedgerEntrySelector.HookState(hooked.Address, key, space.ToString()));

            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(state, space, Payments)));
            await SendAsync(client, sender, Pay(sender, hooked) with
            {
                HookParameters = [new HookParameter { HookParameterName = "4B", HookParameterValue = "07" }],
            });
            Assert.AreEqual("07", (await StateAsync())!.HookStateData);

            // With state in it the scale of the account cannot be lowered.
            await SendAsync(client, hooked, new AccountSet { Account = hooked.Address, HookStateScale = 2 });
            await SendAsync(client, hooked, new AccountSet { Account = hooked.Address, HookStateScale = 1 }, "tecHAS_HOOK_STATE");

            await SendAsync(client, hooked, Set(hooked, HookOperation.Delete()));
            Assert.IsNotNull(await StateAsync(), "deleting the hook keeps its state");

            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(state, space, Payments)));
            Assert.IsNotNull(await StateAsync(), "a new hook with the namespace finds it");

            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(
                state, space, Payments, replaceExisting: true, deleteReplacedState: true)));
            Assert.IsNull(await StateAsync(), "hsfOVERRIDE with hsfNSDELETE");

            await SendAsync(client, sender, Pay(sender, hooked) with
            {
                HookParameters = [new HookParameter { HookParameterName = "4B", HookParameterValue = "07" }],
            });
            await SendAsync(client, hooked, Set(hooked, HookOperation.Delete(deleteState: true)));
            Assert.IsNull(await StateAsync(), "delete with hsfNSDELETE");
        }

        [TestMethod]
        public async Task TestIDeleteWithState_IsFinishedByClearNamespace()
        {
            const int entries = 300;
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(100_000_000), XahauStand.FundAsync(200_000_000));
            (TestAccount sender, TestAccount account) = (accounts[0], accounts[1]);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.State);
            await HookFixtures.WriteStateAsync(sender, account, entries, Limit);
            using Party hooked = new(account);
            await using XahauClient client = await ConnectAsync();
            SetHook delete = Set(hooked, HookOperation.Delete(deleteState: true));
            async Task<uint?> CountAsync() => (await AccountAsync(client, hooked)).HookStateCount;
            Assert.AreEqual((uint)entries, await CountAsync());

            await SendAsync(client, hooked, delete, "tesPARTIAL");
            Assert.IsTrue((await HooksAsync(client, hooked))[0].IsEmpty, "the hook is gone already");
            Assert.AreEqual((uint)(entries - 256), await CountAsync());

            // The same again reports success and leaves the state: the position names no namespace any more.
            await SendAsync(client, hooked, delete);
            Assert.AreEqual((uint)(entries - 256), await CountAsync());

            SetHook clear = Set(hooked, HookOperation.ClearNamespace(HookNamespace.Parse(HookFixtures.Namespace)));
            await SendAsync(client, hooked, clear);
            Assert.IsNull(await CountAsync());
            // A namespace without state is no error.
            await SendAsync(client, hooked, clear);
        }

        [TestMethod]
        public async Task TestIHookOnSetHook_RefusesItsOwnRemoval()
        {
            using Party owner = await FundAsync(100_000_000);
            using Party other = await FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();

            await SendAsync(client, owner, Set(owner, HookOperation.Create(
                code, OwnNamespace(), HookMask.RunOn(XahauTransactionType.SetHook))));

            await SendAsync(client, owner, Pay(owner, other));
            await SendAsync(client, owner, Set(owner, HookOperation.Delete()), "tecHOOK_REJECTED");
            await SendAsync(
                client, owner, Set(owner, HookOperation.Update(collect: false, triggers: HookMask.RunOn())), "tecHOOK_REJECTED");
            Assert.AreEqual(HookHashes.OfCode(code), (await HooksAsync(client, owner))[0].HookHash);
        }

        /// <summary>Code that the ledger has brings the defaults of whoever created it first.</summary>
        [TestMethod]
        public async Task TestIInstall_TakesTheDefaultsOfTheDefinition()
        {
            using Party creator = await FundAsync(100_000_000);
            using Party other = await FundAsync(100_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();
            HookNamespace space = OwnNamespace();
            HookMask mayEmit = HookMask.MayEmit(XahauTransactionType.Payment);

            await SendAsync(client, creator, Set(creator, HookOperation.Create(
                code, space, HookMask.RunOn(),
                parameters: [new HookParameter { HookParameterName = "50", HookParameterValue = "01" }],
                canEmit: mayEmit,
                collect: true)));
            await SendAsync(client, other, Set(other, HookOperation.Install(HookHashes.OfCode(code))));

            InstalledHook installed = (await HooksAsync(client, other))[0];
            Assert.AreEqual(space.ToString(), installed.HookNamespace);
            Assert.AreEqual("01", installed.HookParameters!.Single().HookParameterValue);
            Assert.AreEqual(mayEmit, HookMask.Parse(installed.HookCanEmit!));
            Assert.AreEqual((uint)HookSetFlags.hsfCOLLECT, installed.Flags);
        }

        /// <summary>Creating code that exists installs it, and <c>collect: false</c> has to hold there too.</summary>
        [TestMethod]
        public async Task TestICreate_WithoutCollectDoesNotTakeTheFlagOfTheDefinition()
        {
            using Party creator = await FundAsync(100_000_000);
            using Party other = await FundAsync(100_000_000);
            await using XahauClient client = await ConnectAsync();
            byte[] code = OwnRejectCode();

            await SendAsync(client, creator, Set(creator, HookOperation.Create(
                code, OwnNamespace(), HookMask.RunOn(), collect: true)));
            await SendAsync(client, other, Set(other, HookOperation.Create(code, OwnNamespace(), HookMask.RunOn())));

            Assert.AreEqual((uint)HookSetFlags.hsfCOLLECT, (await HooksAsync(client, creator))[0].Flags);
            Assert.AreEqual(0u, (await HooksAsync(client, other))[0].Flags ?? 0);
        }

        [TestMethod]
        public async Task TestIUpdate_GoesToAPairOfMasksAndBack()
        {
            using Party hooked = await FundAsync(100_000_000);
            using Party other = await FundAsync(50_000_000);
            await using XahauClient client = await ConnectAsync();
            await SendAsync(client, hooked, Set(hooked, HookOperation.Create(OwnRejectCode(), OwnNamespace(), Payments)));

            await SendAsync(client, hooked, Set(hooked, HookOperation.Update(
                collect: false, triggers: HookTriggers.ByDirection(incoming: HookMask.RunOn(), outgoing: Payments))));

            InstalledHook hook = (await HooksAsync(client, hooked))[0];
            Assert.IsNull(hook.HookOn);
            Assert.AreEqual(HookMask.RunOn(), HookMask.Parse(hook.HookOnIncoming!));
            Assert.AreEqual(Payments, HookMask.Parse(hook.HookOnOutgoing!));
            await SendAsync(client, hooked, Pay(hooked, other), "tecHOOK_REJECTED");
            await SendAsync(client, other, Pay(other, hooked));

            await SendAsync(client, hooked, Set(hooked, HookOperation.Update(collect: false, triggers: Payments)));

            hook = (await HooksAsync(client, hooked))[0];
            Assert.AreEqual(Payments, HookMask.Parse(hook.HookOn!));
            Assert.IsNull(hook.HookOnIncoming);
            Assert.IsNull(hook.HookOnOutgoing);
            await SendAsync(client, other, Pay(other, hooked), "tecHOOK_REJECTED");
        }
    }
}
