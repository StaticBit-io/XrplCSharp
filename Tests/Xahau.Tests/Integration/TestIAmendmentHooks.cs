using System;
using System.Buffers.Binary;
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
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// What the amendments of the network change in what hooks do, shown with small hooks of <c>Fixtures/Hooks</c>.
    /// <c>coverage.json</c> names these tests.
    /// </summary>
    [TestClass]
    public class TestIAmendmentHooks
    {
        private const long EmissionFailure = -11;
        private const long TooBig = -3;
        private const long NotAuthorized = -34;
        private const long DivisionByZero = -25;
        private const long TooLittleEntropy = -46;

        [TestMethod]
        public async Task TestIEmit_SendsTheTransactionAndNamesItInTheMetadata()
        {
            TestAccount account = await XahauStand.FundAsync(100_000_000);
            using Party hooked = new(account);
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Emit);
            await using XahauClient client = await RpcStand.ConnectAsync();
            long before = await DropsAsync(client, receiver);

            XahauTransactionResponse sent = (await SendAsync(client, sender, new Invoke
            {
                Account = sender.Address,
                Destination = hooked.Address,
                HookParameters = [Template(Pay(receiver, XahauAmount.Native(1_000_000)))],
            }))!;

            HookEmission emission = sent.Meta!.HookEmissions!.Single();
            Assert.AreEqual(hooked.Address, emission.HookAccount);
            PaymentResponse emitted = (PaymentResponse)await EmittedAsync(client, emission.EmittedTxnId);
            Assert.AreEqual("tesSUCCESS", emitted.Result);
            Assert.AreEqual(hooked.Address, emitted.Account);
            Assert.AreEqual(0u, emitted.Sequence);
            Assert.AreEqual(before + 1_000_000, await DropsAsync(client, receiver));
        }

        [TestMethod]
        public async Task TestIHookCanEmit_LetsAHookEmitOnlyWhatItNames()
        {
            TestAccount account = await XahauStand.FundAsync(100_000_000);
            using Party hooked = new(account);
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            // Code that nobody else has: a definition keeps the canEmit of whoever created it.
            byte[] code = Own(HookFixture.Emit.Code, "not emitted");
            await SendAsync(client, hooked, new SetHook
            {
                Account = hooked.Address,
                Hooks =
                [
                    HookOperation.Create(
                        code,
                        HookNamespace.Parse(HookFixtures.Namespace),
                        HookMask.RunOn(XahauTransactionType.Invoke),
                        canEmit: HookMask.MayEmit(XahauTransactionType.Invoke)),
                ],
            });
            Invoke invoke = new() { Account = sender.Address, Destination = hooked.Address };
            long before = await DropsAsync(client, receiver);

            XahauTransactionResponse refused = (await SendAsync(
                client,
                sender,
                invoke with { HookParameters = [Template(Pay(receiver, XahauAmount.Native(1)))] },
                "tecHOOK_REJECTED"))!;
            XahauTransactionResponse allowed = (await SendAsync(client, sender, invoke with
            {
                HookParameters =
                [
                    Template(new JsonObject { ["TransactionType"] = "Invoke", ["Destination"] = receiver.Address }),
                ],
            }))!;

            Assert.AreEqual(EmissionFailure, refused.Meta!.HookExecutions!.Single().ReturnCode);
            Assert.IsNull(refused.Meta.HookEmissions);
            Assert.AreEqual(before, await DropsAsync(client, receiver));
            XahauTransactionResponse emitted =
                await EmittedAsync(client, allowed.Meta!.HookEmissions!.Single().EmittedTxnId);
            Assert.AreEqual(XahauTransactionType.Invoke, emitted.TransactionType);
        }

        [TestMethod]
        public async Task TestIClaimReward_OfATokenIsPaidByTheHookOfTheIssuer()
        {
            TestAccount account = await XahauStand.FundAsync(100_000_000);
            using Party issuer = new(account);
            using Party holder = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "1000") });
            await SendAsync(client, issuer, new Payment
            {
                Account = issuer.Address,
                Destination = holder.Address,
                Amount = Usd(issuer, "40"),
            });
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Emit);

            XahauTransactionResponse claimed = (await SendAsync(client, holder, new ClaimReward
            {
                Account = holder.Address,
                Issuer = issuer.Address,
                ClaimCurrency = XahauIssue.Issued("USD", issuer.Address),
                HookParameters = [Template(Pay(holder, Usd(issuer, "5")))],
            }))!;

            XahauTransactionResponse reward =
                await EmittedAsync(client, claimed.Meta!.HookEmissions!.Single().EmittedTxnId);
            Assert.AreEqual("tesSUCCESS", reward.Result);
            Assert.AreEqual(45m, await HeldAsync(client, holder, issuer));
        }

        [TestMethod]
        public async Task TestIForeignState_IsWrittenWithAGrantAndRefusedWithout()
        {
            TestAccount[] accounts = await Task.WhenAll(
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party owner = new(accounts[0]);
            using Party writer = new(accounts[1]);
            using Party sender = new(accounts[2]);
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, HookFixture.Foreign);
            await using XahauClient client = await RpcStand.ConnectAsync();
            Invoke invoke = new()
            {
                Account = sender.Address,
                Destination = writer.Address,
                HookParameters = [Parameter("A", Convert.ToHexString(AccountId(owner.Address)))],
            };
            string key = Convert.ToHexString("granted"u8).PadLeft(64, '0');
            Task<HookStateEntry?> State() => EntryAsync<HookStateEntry>(
                client, XahauLedgerEntrySelector.HookState(owner.Address, key, HookFixtures.Namespace));

            // The owner has no hook and so no grant. Before fixHookMap the answer to that was INTERNAL_ERROR.
            XahauTransactionResponse none = (await SendAsync(client, sender, invoke, "tecHOOK_REJECTED"))!;
            Assert.AreEqual(NotAuthorized, none.Meta!.HookExecutions!.Single().ReturnCode);
            await HookFixtures.InstallAsync(accounts[0].Address, accounts[0].Secret, HookFixture.Accept);
            XahauTransactionResponse refused = (await SendAsync(client, sender, invoke, "tecHOOK_REJECTED"))!;
            Assert.AreEqual(NotAuthorized, refused.Meta!.HookExecutions!.Single().ReturnCode);
            Assert.IsNull(await State());

            await SendAsync(client, owner, new SetHook
            {
                Account = owner.Address,
                Hooks =
                [
                    HookOperation.Update(
                        collect: false,
                        grants:
                        [
                            new HookGrant
                            {
                                HookHash = HookHashes.OfCode(HookFixture.Foreign.Code),
                                Authorize = writer.Address,
                            },
                        ]),
                ],
            });
            ulong touched = (await AccountAsync(client, owner)).TouchCount ?? 0;

            await SendAsync(client, sender, invoke);

            Assert.AreEqual(Convert.ToHexString("granted"u8), (await State())!.HookStateData);
            // The owner of the state has no other part in the transaction and is counted once.
            Assert.AreEqual(touched + 1, (await AccountAsync(client, owner)).TouchCount);
        }

        [TestMethod]
        public async Task TestIWeakHook_RunsOnlyWithCollectAndCannotRefuse()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party collecting = new(accounts[0]);
            using Party silent = new(accounts[1]);
            Party[] parties = await PartiesAsync(3);
            using Party first = parties[0];
            using Party second = parties[1];
            using Party bystander = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            foreach (Party issuer in new[] { collecting, silent })
            {
                await SendAsync(
                    client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
                foreach (Party holder in new[] { first, second })
                    await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });
                await SendAsync(client, issuer, new Payment
                {
                    Account = issuer.Address,
                    Destination = first.Address,
                    Amount = Usd(issuer, "10"),
                });
            }
            await SendAsync(
                client,
                collecting,
                new AccountSet { Account = collecting.Address, SetFlag = AccountSetAsfFlag.asfTshCollect });
            await HookFixtures.InstallAsync(accounts[0].Address, accounts[0].Secret, HookFixture.Reject, collect: true);
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, HookFixture.Reject, collect: true);
            ulong issuerTouched = (await AccountAsync(client, collecting)).TouchCount ?? 0;
            ulong senderTouched = (await AccountAsync(client, first)).TouchCount ?? 0;
            ulong bystanderTouched = (await AccountAsync(client, bystander)).TouchCount ?? 0;
            Payment payment = new() { Account = first.Address, Destination = second.Address, Amount = Usd(collecting, "1") };

            XahauTransactionResponse sent = (await SendAsync(client, first, payment))!;

            // The issuer is a weak stakeholder: its hook runs after the payment, which it cannot stop.
            HookExecution execution = sent.Meta!.HookExecutions!.Single();
            Assert.AreEqual(collecting.Address, execution.HookAccount);
            Assert.AreEqual(HookExecutionFlags.None, execution.Flags);
            Assert.IsFalse(execution.IsAccepted);
            Assert.AreEqual(1m, await HeldAsync(client, second, collecting));
            // The stakeholder and the sender are counted once each, the account without a part in it not at all.
            Assert.AreEqual(issuerTouched + 1, (await AccountAsync(client, collecting)).TouchCount);
            Assert.AreEqual(senderTouched + 1, (await AccountAsync(client, first)).TouchCount);
            Assert.AreEqual(bystanderTouched, (await AccountAsync(client, bystander)).TouchCount ?? 0);
            // With hooks the node makes the metadata twice, and the second time keeps the earlier transaction.
            foreach (AffectedNode node in sent.Meta.AffectedNodes!.Where(node => node.Kind == AffectedNodeKind.Modified))
                Assert.IsNotNull(node.PreviousTxnId, node.LedgerEntryTypeName);

            // A check moves the token too. Before IOUIssuerWeakTSH only a payment and an offer told the issuer.
            XahauTransactionResponse written = (await SendAsync(client, first, new CheckCreate
            {
                Account = first.Address,
                Destination = second.Address,
                SendMax = Usd(collecting, "1"),
            }))!;
            XahauTransactionResponse cashed = (await SendAsync(client, second, new CheckCash
            {
                Account = second.Address,
                CheckId = LedgerIds.Check(first.Address, written.Sequence!.Value),
                Amount = Usd(collecting, "1"),
            }))!;
            Assert.AreEqual(collecting.Address, cashed.Meta!.HookExecutions!.Single().HookAccount);

            XahauTransactionResponse other = (await SendAsync(client, first, payment with { Amount = Usd(silent, "1") }))!;

            Assert.IsNull(other.Meta!.HookExecutions, "Without asfTshCollect no weak hook runs.");
        }

        [TestMethod]
        public async Task TestIStakeholders_ADestinationCanRefuseAMintAndAnOwnerCannotRefuseABurn()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party issuer = new(accounts[0]);
            using Party owner = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            URITokenMint mint = new()
            {
                Account = issuer.Address,
                URI = URITokenMint.UriFromText($"first:{issuer.Address}"),
                Amount = XahauAmount.Native(1),
                Destination = owner.Address,
                TypeFlags = URITokenMintFlags.tfBurnable,
            };
            string id = LedgerIds.UriToken(issuer.Address, Convert.FromHexString(mint.URI));
            await SendAsync(client, issuer, mint);
            await SendAsync(
                client, owner, new URITokenBuy { Account = owner.Address, URITokenId = id, Amount = XahauAmount.Native(1) });
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, HookFixture.Reject);

            XahauTransactionResponse refused = (await SendAsync(
                client,
                issuer,
                mint with { URI = URITokenMint.UriFromText($"second:{issuer.Address}") },
                "tecHOOK_REJECTED"))!;
            XahauTransactionResponse burned =
                (await SendAsync(client, issuer, new URITokenBurn { Account = issuer.Address, URITokenId = id }))!;

            Assert.AreEqual(owner.Address, refused.Meta!.HookExecutions!.Single().HookAccount);
            Assert.IsNull(await EntryAsync<URITokenEntry>(client, XahauLedgerEntrySelector.UriTokenById(id)));
            Assert.IsNull(burned.Meta!.HookExecutions, "A weak hook without collect does not run.");
        }

        [TestMethod]
        public async Task TestIStateScale_AllowsEntriesAbove256Bytes()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party hooked = new(account);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Big);
            await using XahauClient client = await RpcStand.ConnectAsync();
            Invoke Write(int size) => new()
            {
                Account = hooked.Address,
                HookParameters = [Parameter("L", size.ToString("X4", System.Globalization.CultureInfo.InvariantCulture))],
            };
            Task<HookStateEntry?> State() => EntryAsync<HookStateEntry>(
                client,
                XahauLedgerEntrySelector.HookState(
                    hooked.Address, Convert.ToHexString("big"u8).PadLeft(64, '0'), HookFixtures.Namespace));

            XahauTransactionResponse refused = (await SendAsync(client, hooked, Write(300), "tecHOOK_REJECTED"))!;
            Assert.AreEqual(TooBig, refused.Meta!.HookExecutions!.Single().ReturnCode);
            await SendAsync(client, hooked, new AccountSet { Account = hooked.Address, HookStateScale = 2 });
            await SendAsync(client, hooked, Write(300));
            Assert.AreEqual(600, (await State())!.HookStateData!.Length);
            await SendAsync(client, hooked, Write(513), "tecHOOK_REJECTED");
            Assert.AreEqual(600, (await State())!.HookStateData!.Length);
        }

        /// <summary>
        /// A field of the type Issue, which the serialized object functions know since HookAPISerializedType240, and what
        /// they answer to data that is no object.
        /// </summary>
        [TestMethod]
        public async Task TestIStoValidate_ReadsAnIssueFieldAndRefusesWhatIsCut()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party hooked = new(account);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Sto);
            await using XahauClient client = await RpcStand.ConnectAsync();
            string issue = XahauProtocol.Codec.Encode(new JsonObject
            {
                ["ClaimCurrency"] = new JsonObject { ["currency"] = "USD", ["issuer"] = RpcStand.Genesis },
            });
            Invoke Ask(string bytes) => new() { Account = hooked.Address, HookParameters = [Parameter("V", bytes)] };

            // The field Paths: one step with an account, then the byte that says another path follows.
            string open = "011201" + Convert.ToHexString(AccountId(RpcStand.Genesis)) + "FF";

            XahauTransactionResponse valid = (await SendAsync(client, hooked, Ask(issue)))!;
            XahauTransactionResponse ended = (await SendAsync(client, hooked, Ask(open[..^2] + "00")))!;
            XahauTransactionResponse unended = (await SendAsync(client, hooked, Ask(open), "tecHOOK_REJECTED"))!;
            XahauTransactionResponse cut = (await SendAsync(client, hooked, Ask(issue[..^2]), "tecHOOK_REJECTED"))!;
            XahauTransactionResponse tooShort = (await SendAsync(client, hooked, Ask("22"), "tecHOOK_REJECTED"))!;

            Assert.AreEqual(1L, valid.Meta!.HookExecutions!.Single().ReturnCode);
            Assert.AreEqual(1L, ended.Meta!.HookExecutions!.Single().ReturnCode);
            // Before fix20260929 paths that were not ended passed as valid.
            Assert.AreEqual(0L, unended.Meta!.HookExecutions!.Single().ReturnCode);
            Assert.AreEqual(0L, cut.Meta!.HookExecutions!.Single().ReturnCode);
            // Before fix20261005 a single byte gave TOO_SMALL instead of "not valid".
            Assert.AreEqual(0L, tooShort.Meta!.HookExecutions!.Single().ReturnCode);
        }

        [TestMethod]
        public async Task TestIFloatDivide_GivesTheExactQuotient()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party hooked = new(account);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Divide);
            await using XahauClient client = await RpcStand.ConnectAsync();
            Invoke By(string divisor) => new() { Account = hooked.Address, HookParameters = [Parameter("D", divisor)] };

            XahauTransactionResponse half = (await SendAsync(client, hooked, By("04")))!;
            XahauTransactionResponse zero = (await SendAsync(client, hooked, By("00"), "tecHOOK_REJECTED"))!;

            // Before fixFloatDivide 2 divided by 4 was 0.4999999999999999.
            Assert.AreEqual(500_000L, half.Meta!.HookExecutions!.Single().ReturnCode);
            Assert.AreEqual(DivisionByZero, zero.Meta!.HookExecutions!.Single().ReturnCode);
        }

        /// <summary>The stand has no validator that gives entropy, so no draw succeeds here.</summary>
        [TestMethod]
        public async Task TestIDice_HasNoEntropyOnTheStand()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party hooked = new(account);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Dice);
            await using XahauClient client = await RpcStand.ConnectAsync();

            XahauTransactionResponse refused = (await SendAsync(
                client, hooked, new Invoke { Account = hooked.Address }, "tecHOOK_REJECTED"))!;

            Assert.AreEqual(TooLittleEntropy, refused.Meta!.HookExecutions!.Single().ReturnCode);
        }

        [TestMethod]
        public async Task TestIHookWithoutAcceptOrRollback_RefusesTheTransaction()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party hooked = new(account);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Silent);
            await using XahauClient client = await RpcStand.ConnectAsync();

            XahauTransactionResponse refused = (await SendAsync(
                client, hooked, new Invoke { Account = hooked.Address }, "tecHOOK_REJECTED"))!;

            Assert.AreEqual("UNSET", refused.Meta!.HookExecutions!.Single().Result);
        }

        [TestMethod]
        public async Task TestINesting_IsAllowedTo32LevelsAndNoMore()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party owner = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            SetHook Install(HookFixture hook) => new()
            {
                Account = owner.Address,
                Hooks = [HookOperation.Create(hook.Code, HookNamespace.Parse(HookFixtures.Namespace), HookMask.RunOn())],
            };
            async Task<bool?> ValidAsync(HookFixture hook)
                => (await client.ValidateHookAsync(hook.Code).WaitAsync(RpcStand.Limit)).Valid;

            // Before fixGuardDepth32 the limit was 16.
            Assert.AreEqual(true, await ValidAsync(HookFixture.Nested32));
            Assert.AreEqual(false, await ValidAsync(HookFixture.Nested33));
            await SendAsync(client, owner, Install(HookFixture.Nested32));
            JsonNode answer = await XahauStand.SubmitAsync(Install(HookFixture.Nested33).ToJson(), account.Secret);
            Assert.AreEqual("temMALFORMED", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        private static HookParameter Parameter(string name, string hex)
            => new() { HookParameterName = Convert.ToHexString(Encoding.UTF8.GetBytes(name)), HookParameterValue = hex };

        private static JsonObject Pay(Party destination, XahauAmount amount) => new()
        {
            ["TransactionType"] = "Payment",
            ["Destination"] = destination.Address,
            ["Amount"] = System.Text.Json.JsonSerializer.SerializeToNode(amount, Json.XahauJsonOptions.Default),
        };

        /// <summary>The parameter <c>T</c> of the emitting hook: the type and the fields of what it has to send.</summary>
        private static HookParameter Template(JsonObject transaction)
            => Parameter("T", XahauProtocol.Codec.Encode(transaction));

        /// <summary>The same code with four letters of chance in one of its texts.</summary>
        private static byte[] Own(byte[] code, string text)
        {
            byte[] own = (byte[])code.Clone();
            int at = own.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text));
            Assert.IsTrue(at >= 0, text);
            for (int i = 0; i < 4; i++)
                own[at + i] = (byte)('a' + RandomNumberGenerator.GetInt32(26));
            return own;
        }

        private static byte[] AccountId(string address)
            => Xrpl.AddressCodec.XrplCodec.DecodeAccountID(address);

        /// <summary>Waits until an emitted transaction is in a validated ledger.</summary>
        private static async Task<XahauTransactionResponse> EmittedAsync(IXahauClient client, string hash)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(90);
            while (true)
            {
                JsonObject answer = await XahauStand.CallAsync("tx", new JsonObject { ["transaction"] = hash });
                if (answer["validated"]?.GetValue<bool>() == true)
                    break;
                Assert.IsTrue(DateTime.UtcNow < limit, $"The emitted transaction {hash} did not get into a ledger.");
                await Task.Delay(1000);
            }
            return (await RpcStand.CallAsync<XahauTransactionResponse>(client, new TxRequest { Transaction = hash })).Result;
        }
    }
}
