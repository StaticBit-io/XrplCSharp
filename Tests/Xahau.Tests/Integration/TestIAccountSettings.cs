using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The settings of an account and who can sign for it, made with the classes of the library.</summary>
    [TestClass]
    public class TestIAccountSettings
    {
        private const string Hash = WalletTransactions.Hash;
        private const string Document = "<html></html>";

        /// <summary>One account for all rows that the node refuses: such a transaction changes nothing.</summary>
        private static readonly Lazy<Task<TestAccount>> Refused = new(() => XahauStand.FundAsync(50_000_000));

        /// <summary>
        /// Settings with a flag of the account that can be turned on and off. Clawback, giving up the freeze and the master key
        /// have tests of their own.
        /// </summary>
        private static readonly Dictionary<AccountSetAsfFlag, AccountRootFlags> Settings = new()
        {
            [AccountSetAsfFlag.asfRequireDest] = AccountRootFlags.RequireDestTag,
            [AccountSetAsfFlag.asfRequireAuth] = AccountRootFlags.RequireAuth,
            [AccountSetAsfFlag.asfDisallowXRP] = AccountRootFlags.DisallowXrp,
            [AccountSetAsfFlag.asfGlobalFreeze] = AccountRootFlags.GlobalFreeze,
            [AccountSetAsfFlag.asfDefaultRipple] = AccountRootFlags.DefaultRipple,
            [AccountSetAsfFlag.asfDepositAuth] = AccountRootFlags.DepositAuth,
            [AccountSetAsfFlag.asfTshCollect] = AccountRootFlags.TshCollect,
            [AccountSetAsfFlag.asfDisallowIncomingCheck] = AccountRootFlags.DisallowIncomingCheck,
            [AccountSetAsfFlag.asfDisallowIncomingPayChan] = AccountRootFlags.DisallowIncomingPayChan,
            [AccountSetAsfFlag.asfDisallowIncomingTrustline] = AccountRootFlags.DisallowIncomingTrustline,
            [AccountSetAsfFlag.asfDisallowIncomingRemit] = AccountRootFlags.DisallowIncomingRemit,
        };

        [TestMethod]
        public async Task TestIAccountSet_WritesAndRemovesEachField()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, party, new AccountSet
            {
                Account = party.Address,
                DomainText = "example.com",
                EmailHash = "98B4375E4D753221D2C6E8AAB7BD3F24",
                MessageKey = party.Key.PublicKey.ToUpperInvariant(),
                WalletLocator = Hash,
                TransferRate = 1_005_000_000,
                TickSize = 5,
                HookStateScale = 4,
                SetFlag = AccountSetAsfFlag.asfTshCollect,
                TypeFlags = AccountSetFlags.tfRequireDestTag,
            });

            AccountRootEntry account = await AccountAsync(client, party);
            Assert.AreEqual(RpcStand.Hex("example.com"), account.Domain);
            Assert.AreEqual("98B4375E4D753221D2C6E8AAB7BD3F24", account.EmailHash);
            Assert.AreEqual(party.Key.PublicKey, account.MessageKey, ignoreCase: true);
            Assert.AreEqual(Hash, account.WalletLocator);
            Assert.AreEqual(1_005_000_000u, account.TransferRate);
            Assert.AreEqual((byte)5, account.TickSize);
            Assert.AreEqual((ushort)4, account.HookStateScale);
            Assert.AreEqual(AccountRootFlags.TshCollect | AccountRootFlags.RequireDestTag, account.EntryFlags);

            await SendAsync(client, party, new AccountSet
            {
                Account = party.Address,
                Domain = "",
                EmailHash = new string('0', 32),
                MessageKey = "",
                WalletLocator = new string('0', 64),
                TransferRate = 0,
                TickSize = 0,
                HookStateScale = 1,
                ClearFlag = AccountSetAsfFlag.asfTshCollect,
                TypeFlags = AccountSetFlags.tfOptionalDestTag,
            });

            account = await AccountAsync(client, party);
            Assert.IsNull(account.Domain);
            Assert.IsNull(account.EmailHash);
            Assert.IsNull(account.MessageKey);
            Assert.IsNull(account.WalletLocator);
            Assert.IsNull(account.TransferRate);
            Assert.IsNull(account.TickSize);
            Assert.IsNull(account.HookStateScale);
            Assert.AreEqual(AccountRootFlags.None, account.EntryFlags);
        }

        /// <summary>One setting for each transaction, so there are many. They go into the ledger together.</summary>
        [TestMethod]
        public async Task TestIAccountSet_TurnsEachSettingOnAndOff()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAllAsync(client, party, Settings.Keys
                .Select(setting => new AccountSet { Account = party.Address, SetFlag = setting }).ToArray());
            Assert.AreEqual(
                Settings.Values.Aggregate((all, flag) => all | flag), (await AccountAsync(client, party)).EntryFlags);

            await SendAllAsync(client, party, Settings.Keys
                .Select(setting => new AccountSet { Account = party.Address, ClearFlag = setting }).ToArray());
            Assert.AreEqual(AccountRootFlags.None, (await AccountAsync(client, party)).EntryFlags);
        }

        /// <summary>The trap of an issuer: the node says that it succeeded, and the tokens stay frozen.</summary>
        [TestMethod]
        public async Task TestINoFreeze_MakesTheGlobalFreezeFinal()
        {
            using Party issuer = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            AccountSet Set(AccountSetAsfFlag setting) => new() { Account = issuer.Address, SetFlag = setting };
            AccountSet thaw = new() { Account = issuer.Address, ClearFlag = AccountSetAsfFlag.asfGlobalFreeze };

            await SendAsync(client, issuer, Set(AccountSetAsfFlag.asfGlobalFreeze));
            await SendAsync(client, issuer, thaw);
            Assert.AreEqual(AccountRootFlags.None, (await AccountAsync(client, issuer)).EntryFlags);

            await SendAsync(client, issuer, Set(AccountSetAsfFlag.asfNoFreeze));
            await SendAsync(client, issuer, Set(AccountSetAsfFlag.asfGlobalFreeze));
            await SendAsync(client, issuer, thaw);
            Assert.AreEqual(
                AccountRootFlags.NoFreeze | AccountRootFlags.GlobalFreeze, (await AccountAsync(client, issuer)).EntryFlags);
        }

        /// <summary>
        /// What the node takes, with <c>tesSUCCESS</c> and the fee, and does not do. The wallet refuses it, so the node signs here.
        /// </summary>
        [TestMethod]
        public async Task TestIWhatTheNodeIgnores_TheWalletRefuses()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            using Party first = new(accounts[0]);
            using Party second = new(accounts[1]);
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, first, new AccountSet { Account = first.Address, SetFlag = AccountSetAsfFlag.asfNoFreeze });
            await SendAsync(
                client, second, new AccountSet { Account = second.Address, SetFlag = AccountSetAsfFlag.asfAllowTrustLineClawback });
            List<string> signable = new();

            async Task IgnoredAsync(TestAccount account, JsonObject fields)
            {
                fields["Account"] = account.Address;
                try
                {
                    XahauWallet.Check(fields, XahauNetwork.Mainnet);
                    signable.Add(fields.ToJsonString());
                }
                catch (XahauTransactionException)
                {
                    // As it should be.
                }
                JsonNode answer = await XahauStand.SubmitAsync(fields, account.Secret);
                Assert.AreEqual("tesSUCCESS", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
            }

            await IgnoredAsync(accounts[0], new JsonObject { ["TransactionType"] = "AccountSet", ["ClearFlag"] = 6 });
            await IgnoredAsync(accounts[1], new JsonObject { ["TransactionType"] = "AccountSet", ["ClearFlag"] = 17 });
            await IgnoredAsync(accounts[0], new JsonObject
            {
                ["TransactionType"] = "AccountSet",
                ["SetFlag"] = 10,
                ["NFTokenMinter"] = second.Address,
            });
            await IgnoredAsync(accounts[0], new JsonObject
            {
                ["TransactionType"] = "TrustSet",
                ["LimitAmount"] = RpcStand.Issued("5", accounts[1]),
                ["Flags"] = (uint)(TrustSetFlags.tfSetNoRipple | TrustSetFlags.tfClearNoRipple),
            });

            AccountRootEntry account = await AccountAsync(client, first);
            Assert.AreEqual(AccountRootFlags.NoFreeze, account.EntryFlags);
            Assert.IsNull(account.NFTokenMinter);
            Assert.AreEqual(AccountRootFlags.AllowTrustLineClawback, (await AccountAsync(client, second)).EntryFlags);
            RippleStateEntry line = (await LineAsync(client, first, second))!;
            Assert.IsFalse(line.EntryFlags!.Value.HasFlag(
                line.LowLimit!.Issuer == first.Address ? RippleStateFlags.LowNoRipple : RippleStateFlags.HighNoRipple));
            Assert.AreEqual("", string.Join('\n', signable), "The wallet would sign these.");
        }

        /// <summary>The account says no to trust lines, and an existing one can still be changed.</summary>
        [TestMethod]
        public async Task TestIAccountSet_KeepsTrustLinesAway()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party before = parties[1];
            using Party after = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            TrustSet line = new() { Account = before.Address, LimitAmount = Usd(issuer, "100") };
            await SendAsync(client, before, line);
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDisallowIncomingTrustline,
            });

            await SendAsync(client, after, line with { Account = after.Address }, "tecNO_PERMISSION");
            await SendAsync(client, before, line with { LimitAmount = Usd(issuer, "200") });

            Assert.IsNull(await LineAsync(client, after, issuer));
        }

        [TestMethod]
        public async Task TestIAccountTxnId_HasToBeThePreviousTransaction()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfAccountTxnID });
            string previous = (await SendAsync(client, party, new AccountSet { Account = party.Address }))!.Hash!;
            Assert.AreEqual(previous, (await AccountAsync(client, party)).AccountTxnId);

            await SendAsync(client, party, new AccountSet { Account = party.Address, AccountTxnId = Hash }, "tefWRONG_PRIOR");
            await SendAsync(client, party, new AccountSet { Account = party.Address, AccountTxnId = previous });
        }

        /// <summary>
        /// The state hook refuses a transaction without its parameter, so every setting carries it. It writes one entry, under
        /// the same key every time.
        /// </summary>
        [TestMethod]
        public async Task TestIHookStateScale_CountsForEveryEntryAndCannotBeLoweredWhileThereIsOne()
        {
            TestAccount account = await XahauStand.FundAsync(3_000_000);
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.State);
            using Party party = new(account);
            await using XahauClient client = await RpcStand.ConnectAsync();
            AccountSet scale = new()
            {
                Account = party.Address,
                HookParameters =
                [
                    new HookParameter { HookParameterName = RpcStand.Hex("K"), HookParameterValue = RpcStand.Hex("k") },
                ],
            };
            await SendAsync(client, party, scale);
            uint before = (await AccountAsync(client, party)).OwnerCount!.Value;

            // 16 units for the entry need more reserve than the account has.
            await SendAsync(client, party, scale with { HookStateScale = 16 }, "tecINSUFFICIENT_RESERVE");
            await SendAsync(client, party, scale with { HookStateScale = 2 });

            AccountRootEntry raised = await AccountAsync(client, party);
            Assert.AreEqual((ushort)2, raised.HookStateScale);
            Assert.AreEqual(before + 1, raised.OwnerCount, "The entry counts twice.");

            await SendAsync(client, party, scale with { HookStateScale = 1 }, "tecHAS_HOOK_STATE");
            Assert.AreEqual((ushort)2, (await AccountAsync(client, party)).HookStateScale);
        }

        [TestMethod]
        public async Task TestIAccountSet_WritesAndRemovesTheAppLoader()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            Task<AppLoaderEntry?> Loader() => EntryAsync<AppLoaderEntry>(client, XahauLedgerEntrySelector.AppLoader(party.Address));

            XahauTransactionResponse sent = (await SendAsync(
                client, party, new AccountSet { Account = party.Address, AppLoader = RpcStand.Hex(Document) }))!;
            Assert.AreEqual(XahauAmount.Native(10 + Document.Length), sent.Fee, "A drop for each byte.");
            Assert.AreEqual(RpcStand.Hex(Document), (await Loader())!.AppLoader);

            await SendAsync(client, party, new AccountSet { Account = party.Address, AppLoader = "" });
            Assert.IsNull(await Loader());
            Assert.AreEqual(2u, (await AccountAsync(client, party)).AppLoaderSequence);
        }

        /// <summary>Sent past the wallet, so that the test stays when the wallet looks at the document too.</summary>
        [TestMethod]
        public async Task TestIAppLoader_HasToBeADocument()
        {
            TestAccount account = await Refused.Value;
            AccountSet broken = new() { Account = account.Address, AppLoader = RpcStand.Hex("hello") };

            JsonNode answer = await XahauStand.SubmitAsync(broken.ToJson(), account.Secret);

            Assert.AreEqual("temMALFORMED", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        /// <summary>The whole life of a regular key, up to the point where the node saves the account from being lost.</summary>
        [TestMethod]
        public async Task TestISetRegularKey_SetsAndRemovesTheKeyButNotTheLastOne()
        {
            using Party party = (await PartiesAsync(1))[0];
            using LedgerKey regular = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519");
            await using XahauClient client = await RpcStand.ConnectAsync();
            AccountSet disable = new() { Account = party.Address, SetFlag = AccountSetAsfFlag.asfDisableMaster };
            SetRegularKey remove = new() { Account = party.Address, RegularKey = null };

            await SendAsync(client, party, disable, "tecNO_ALTERNATIVE_KEY");
            XahauTransactionResponse set = (await SendAsync(
                client, party, new SetRegularKey { Account = party.Address, RegularKey = regular.DerivedAddress }))!;
            Assert.AreEqual(XahauAmount.Native(0), set.Fee, "The first one with the master key is free.");
            Assert.AreEqual(regular.DerivedAddress, (await AccountAsync(client, party)).RegularKey);

            await SendAsync(client, party, disable);
            await SendAsync(client, regular, remove, "tecNO_ALTERNATIVE_KEY");
            await SendAsync(client, regular, new AccountSet { Account = party.Address, ClearFlag = AccountSetAsfFlag.asfDisableMaster });
            XahauTransactionResponse removed = (await SendAsync(client, party, remove))!;

            Assert.AreEqual(XahauAmount.Native(10), removed.Fee, "The second one is not.");
            Assert.IsNull((await AccountAsync(client, party)).RegularKey);
        }

        [TestMethod]
        public async Task TestISignerListSet_SetsAndDeletesTheListButNotTheLastWayToSign()
        {
            Party[] parties = await PartiesAsync(2);
            using Party party = parties[0];
            using Party receiver = parties[1];
            using LedgerKey first = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519");
            using LedgerKey second = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "secp256k1");
            LedgerKey[] signers = [first, second];
            await using XahauClient client = await RpcStand.ConnectAsync();
            SignerListSet delete = new() { Account = party.Address, SignerQuorum = 0 };
            Task<SignerListEntry?> List() => EntryAsync<SignerListEntry>(
                client, XahauLedgerEntrySelector.Index(Utils.LedgerIds.SignerList(party.Address)));

            await SendAsync(client, party, new SignerListSet
            {
                Account = party.Address,
                SignerQuorum = 3,
                SignerEntries =
                [
                    new SignerEntry { Account = first.DerivedAddress, SignerWeight = 2, WalletLocator = Hash },
                    new SignerEntry { Account = second.DerivedAddress, SignerWeight = 1 },
                ],
            });

            SignerListEntry list = (await List())!;
            Assert.AreEqual(3u, list.SignerQuorum);
            Assert.AreEqual(2, list.SignerEntries!.Count);
            SignerEntry heavy = list.SignerEntries.Single(entry => entry.Account == first.DerivedAddress);
            Assert.AreEqual((ushort)2, heavy.SignerWeight);
            Assert.AreEqual(Hash, heavy.WalletLocator);
            Assert.AreEqual(1u, (await AccountAsync(client, party)).OwnerCount, "A list counts once, however long it is.");

            await SendAsync(client, party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfDisableMaster });
            Payment payment = new()
            {
                Account = party.Address,
                Destination = receiver.Address,
                Amount = XahauAmount.Native(1_000_000),
            };
            await SendAsync(client, [first], payment, "tefBAD_QUORUM");
            await SendAsync(client, signers, payment);
            Assert.AreEqual(51_000_000, await DropsAsync(client, receiver));
            await SendAsync(client, signers, delete, "tecNO_ALTERNATIVE_KEY");

            await SendAsync(client, signers, new AccountSet { Account = party.Address, ClearFlag = AccountSetAsfFlag.asfDisableMaster });
            await SendAsync(client, party, delete);
            Assert.IsNull(await List());
        }

        [TestMethod]
        public async Task TestISignerListSet_Takes32Signers()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, party, new SignerListSet
            {
                Account = party.Address,
                SignerQuorum = 32,
                SignerEntries = Addresses(32)
                    .Select(address => new SignerEntry { Account = address, SignerWeight = 1, WalletLocator = Hash }).ToList(),
            });

            SignerListEntry list = (await EntryAsync<SignerListEntry>(
                client, XahauLedgerEntrySelector.Index(Utils.LedgerIds.SignerList(party.Address))))!;
            Assert.AreEqual(32, list.SignerEntries!.Count);
            Assert.IsTrue(list.SignerEntries.All(entry => entry.WalletLocator == Hash));
        }

        /// <summary>
        /// The rules that the classes leave to the wallet are those of the node. The node signs here, because the wallet does
        /// not.
        /// </summary>
        [TestMethod]
        [DataRow("payment to oneself", "temREDUNDANT")]
        [DataRow("limit without the partial flag", "temBAD_AMOUNT")]
        [DataRow("trust line for XAH", "temBAD_LIMIT")]
        [DataRow("set and clear", "temINVALID_FLAG")]
        [DataRow("transfer rate", "temBAD_TRANSFER_RATE")]
        [DataRow("transfer rate above 100 percent", "temBAD_TRANSFER_RATE")]
        [DataRow("tick size", "temBAD_TICK_SIZE")]
        [DataRow("state scale", "temMALFORMED")]
        [DataRow("own key", "temBAD_REGKEY")]
        [DataRow("quorum", "temBAD_QUORUM")]
        [DataRow("33 signers", "temMALFORMED")]
        [DataRow("own permission", "temCANNOT_PREAUTH_SELF")]
        [DataRow("251 tickets", "temINVALID_COUNT")]
        [DataRow("own token", "temBAD_AMOUNT")]
        public async Task TestIWhatTheWalletRefuses_TheNodeRefusesToo(string mistake, string expected)
        {
            TestAccount account = await Refused.Value;
            XahauTransaction transaction = Mistake(mistake, account.Address);

            Assert.ThrowsExactly<XahauTransactionException>(() => XahauWallet.Check(transaction, XahauNetwork.Mainnet));
            JsonNode answer = await XahauStand.SubmitAsync(transaction.ToJson(), account.Secret);

            Assert.AreEqual(expected, answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        private static XahauTransaction Mistake(string name, string account)
        {
            string other = RpcStand.Genesis;
            XahauAmount token = XahauAmount.Issued("USD", other, "1");
            return name switch
            {
                "payment to oneself" => new Payment { Account = account, Destination = account, Amount = XahauAmount.Native(1) },
                "limit without the partial flag" =>
                    new Payment { Account = account, Destination = other, Amount = token, DeliverMin = token },
                "trust line for XAH" => new TrustSet { Account = account, LimitAmount = XahauAmount.Native(1) },
                "set and clear" => new AccountSet
                {
                    Account = account,
                    SetFlag = AccountSetAsfFlag.asfTshCollect,
                    ClearFlag = AccountSetAsfFlag.asfTshCollect,
                },
                "transfer rate" => new AccountSet { Account = account, TransferRate = 5 },
                "transfer rate above 100 percent" => new AccountSet { Account = account, TransferRate = 2_000_000_001 },
                "tick size" => new AccountSet { Account = account, TickSize = 17 },
                "state scale" => new AccountSet { Account = account, HookStateScale = 17 },
                "own key" => new SetRegularKey { Account = account, RegularKey = account },
                "quorum" => Signers(account, 2, 3),
                "33 signers" => Signers(account, 33, 1),
                "own permission" => new DepositPreauth { Account = account, Authorize = account },
                "251 tickets" => new TicketCreate { Account = account, TicketCount = 251 },
                "own token" => new Clawback { Account = account, Amount = XahauAmount.Issued("USD", account, "1") },
                _ => throw new ArgumentException(name, nameof(name)),
            };
        }

        private static SignerListSet Signers(string account, int count, uint quorum) => new()
        {
            Account = account,
            SignerQuorum = quorum,
            SignerEntries = Addresses(count).Select(address => new SignerEntry { Account = address, SignerWeight = 1 }).ToList(),
        };

        private static IEnumerable<string> Addresses(int count) => Enumerable.Range(1, count)
            .Select(i => LedgerKey.FromEntropy(Enumerable.Repeat((byte)i, 16).ToArray(), "ed25519").DerivedAddress);
    }
}
