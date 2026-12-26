using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// What the amendments of the network change in what the node takes and records, where no test of a transaction type
    /// shows it. <c>coverage.json</c> names these tests.
    /// </summary>
    [TestClass]
    public class TestIAmendmentRules
    {
        /// <summary>A secp256k1 signature has a second form with the same meaning; the node takes the lower one only.</summary>
        [TestMethod]
        public async Task TestISignature_ThatIsNotFullyCanonicalIsRefused()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await using XahauClient client = await RpcStand.ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(accounts[0].Secret);
            XahauWallet wallet = new(key, client.Network);
            Payment payment = new()
            {
                Account = accounts[0].Address,
                Destination = accounts[1].Address,
                Amount = XahauAmount.Native(1),
            };
            XahauSignature signed = wallet.Sign(await client.Autofill(payment, AutofillOptions.SignedBy(key)));
            JsonObject json = XahauProtocol.Codec.Decode(signed.Blob).AsObject();
            json["TxnSignature"] = OtherForm(json["TxnSignature"]!.GetValue<string>());

            JsonObject refused = await XahauStand.CallAsync(
                "submit", new JsonObject { ["tx_blob"] = XahauProtocol.Codec.Encode(json) });

            Assert.AreEqual("invalidTransaction", refused["error"]?.GetValue<string>(), refused.ToJsonString());
            StringAssert.Contains(refused["error_exception"]!.GetValue<string>(), "signature", StringComparison.OrdinalIgnoreCase);
            JsonNode taken = await XahauStand.SubmitBlobAsync(signed.Blob);
            Assert.AreEqual("tesSUCCESS", taken["engine_result"]!.GetValue<string>(), taken.ToJsonString());
        }

        /// <summary>A transaction the network makes is not taken from anybody.</summary>
        [TestMethod]
        [DataRow("Cron")]
        [DataRow("UNLModify")]
        [DataRow("UNLReport")]
        [DataRow("Entropy")]
        public async Task TestIPseudoTransaction_IsNotTakenFromAClient(string type)
        {
            JsonObject transaction = new()
            {
                ["TransactionType"] = type,
                ["Account"] = "rrrrrrrrrrrrrrrrrrrrrhoLvTp",
                ["Sequence"] = 0,
                ["Fee"] = "0",
                ["SigningPubKey"] = "",
                ["TxnSignature"] = "",
                ["LedgerSequence"] = 100,
            };
            switch (type)
            {
                case "Cron":
                    transaction["Owner"] = RpcStand.Genesis;
                    break;
                case "UNLModify":
                    transaction["UNLModifyDisabling"] = 1;
                    transaction["UNLModifyValidator"] = "ED" + new string('1', 64);
                    break;
                case "Entropy":
                    transaction["PublicKey"] = "ED" + new string('1', 64);
                    transaction["NextRandomDigest"] = new string('1', 64);
                    break;
                default:
                    transaction["ActiveValidator"] = new JsonObject { ["PublicKey"] = "ED" + new string('1', 64) };
                    break;
            }

            JsonObject refused = await XahauStand.CallAsync(
                "submit", new JsonObject { ["tx_blob"] = XahauProtocol.Codec.Encode(transaction) });

            Assert.AreEqual("invalidTransaction", refused["error"]?.GetValue<string>(), refused.ToJsonString());
            StringAssert.Contains(refused["error_exception"]!.GetValue<string>(), "pseudo", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Sent past the wallet, which refuses each of these.</summary>
        [TestMethod]
        [DataRow("unknown flag of a SetHook", "temINVALID_FLAG")]
        [DataRow("unknown flag of a SignerListSet", "temINVALID_FLAG")]
        [DataRow("unknown flag of a ClaimReward", "temINVALID_FLAG")]
        [DataRow("unknown flag of an EscrowCreate", "temINVALID_FLAG")]
        [DataRow("remit to the account zero", "temMALFORMED")]
        [DataRow("empty name of a hook", "temMALFORMED")]
        public async Task TestIWhatTheNodeChecksSinceAnAmendment_IsRefused(string mistake, string expected)
        {
            TestAccount account = await XahauStand.FundAsync(10_000_000);
            JsonObject transaction = mistake switch
            {
                "unknown flag of a SetHook" => new JsonObject
                {
                    ["TransactionType"] = "SetHook",
                    ["Flags"] = 1,
                    ["Hooks"] = new JsonArray(new JsonObject { ["Hook"] = new JsonObject() }),
                },
                "unknown flag of a SignerListSet" => new JsonObject
                {
                    ["TransactionType"] = "SignerListSet",
                    ["Flags"] = 1,
                    ["SignerQuorum"] = 0,
                },
                "unknown flag of a ClaimReward" => new JsonObject { ["TransactionType"] = "ClaimReward", ["Flags"] = 2 },
                "unknown flag of an EscrowCreate" => new JsonObject
                {
                    ["TransactionType"] = "EscrowCreate",
                    ["Flags"] = 1,
                    ["Destination"] = RpcStand.Genesis,
                    ["Amount"] = "1",
                    ["FinishAfter"] = 4_000_000_000u,
                },
                "remit to the account zero" => new JsonObject
                {
                    ["TransactionType"] = "Remit",
                    ["Destination"] = "rrrrrrrrrrrrrrrrrrrrrhoLvTp",
                },
                "empty name of a hook" => new JsonObject { ["TransactionType"] = "AccountSet", ["HookName"] = "" },
                _ => throw new ArgumentException(mistake, nameof(mistake)),
            };
            transaction["Account"] = account.Address;

            JsonNode answer = await XahauStand.SubmitAsync(transaction, account.Secret);

            Assert.AreEqual(expected, answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        /// <summary>The same forms with what the node takes, so that the refusals above are of the one thing.</summary>
        [TestMethod]
        public async Task TestIAHookName_IsTakenWithAnyTransaction()
        {
            TestAccount account = await XahauStand.FundAsync(10_000_000);

            JsonNode answer = await XahauStand.SubmitAsync(
                new JsonObject { ["TransactionType"] = "AccountSet", ["Account"] = account.Address, ["HookName"] = "61" },
                account.Secret);

            Assert.AreEqual("tesSUCCESS", answer["engine_result"]!.GetValue<string>(), answer.ToJsonString());
        }

        /// <summary>An amount of more XAH than there can be is not read at all.</summary>
        [TestMethod]
        public async Task TestIAmountAboveAllXah_IsNotRead()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await using XahauClient client = await RpcStand.ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(accounts[0].Secret);
            Payment payment = new()
            {
                Account = accounts[0].Address,
                Destination = accounts[1].Address,
                Amount = XahauAmount.Native(123_456),
            };
            string blob = new XahauWallet(key, client.Network)
                .Sign(await client.Autofill(payment, AutofillOptions.SignedBy(key))).Blob;
            // The field Amount (61) with the sign bit for a positive number of drops.
            string amount = "61" + (0x4000000000000000UL | 123_456UL).ToString("X16", CultureInfo.InvariantCulture);
            string above = "61" + (0x4000000000000000UL | 200_000_000_000_000_000UL).ToString("X16", CultureInfo.InvariantCulture);
            Assert.IsTrue(blob.Contains(amount, StringComparison.Ordinal), blob);

            JsonObject refused = await XahauStand.CallAsync(
                "submit", new JsonObject { ["tx_blob"] = blob.Replace(amount, above, StringComparison.Ordinal) });

            Assert.AreEqual("invalidTransaction", refused["error"]?.GetValue<string>(), refused.ToJsonString());
        }

        [TestMethod]
        public async Task TestISignerList_CountsOnceAndNeedsThatReserve()
        {
            using Party poor = new(await XahauStand.FundAsync(1_100_000));
            using Party enough = new(await XahauStand.FundAsync(1_300_000));
            await using XahauClient client = await RpcStand.ConnectAsync();
            SignerListSet list = new()
            {
                Account = poor.Address,
                SignerQuorum = 8,
                SignerEntries = Enumerable.Range(1, 8)
                    .Select(_ => new SignerEntry { Account = NewAddress(), SignerWeight = 1 }).ToList(),
            };

            await SendAsync(client, poor, list, "tecINSUFFICIENT_RESERVE");
            // Before MultiSignReserve a list of 8 counted as 10 objects, 2 XAH of reserve.
            await SendAsync(client, enough, list with { Account = enough.Address });

            Assert.AreEqual(1u, (await AccountAsync(client, enough)).OwnerCount);
        }

        [TestMethod]
        public async Task TestIOwnerDirectory_NamesTheTransactionThatChangedIt()
        {
            Party[] parties = await PartiesAsync(2);
            using Party owner = parties[0];
            using Party other = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();

            XahauTransactionResponse sent =
                (await SendAsync(client, owner, new TicketCreate { Account = owner.Address, TicketCount = 1 }))!;

            DirectoryNodeEntry directory = (await EntryAsync<DirectoryNodeEntry>(
                client, XahauLedgerEntrySelector.OwnerDirectory(owner.Address)))!;
            Assert.AreEqual(sent.Hash, directory.PreviousTxnId);
            Assert.AreEqual(sent.LedgerIndex, directory.PreviousTxnLgrSeq);
            Assert.IsNull(await EntryAsync<DirectoryNodeEntry>(
                client, XahauLedgerEntrySelector.OwnerDirectory(other.Address)));
        }

        /// <summary>How XahauGenesis numbers the accounts, and where their sequence starts.</summary>
        [TestMethod]
        public async Task TestINewAccount_HasAnIndexAndASequenceOfItsTime()
        {
            Party[] parties = await PartiesAsync(2);
            using Party first = parties[0];
            using Party second = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            FeeSettingsEntry fees = (await EntryAsync<FeeSettingsEntry>(client, XahauLedgerEntrySelector.FeeSettings()))!;

            AccountRootEntry one = await AccountAsync(client, first);
            AccountRootEntry two = await AccountAsync(client, second);

            Assert.IsNotNull(one.AccountIndex);
            Assert.AreNotEqual(one.AccountIndex, two.AccountIndex);
            Assert.IsTrue(fees.AccountCount > Math.Max(one.AccountIndex!.Value, two.AccountIndex!.Value));
            // Seconds since 2000: the close time of the ledger before the one that created the account.
            Assert.IsTrue(one.Sequence > 800_000_000u, $"{one.Sequence}");
        }

        [TestMethod]
        public async Task TestIFeeSettings_AreInDrops()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();

            FeeSettingsEntry fees = (await EntryAsync<FeeSettingsEntry>(client, XahauLedgerEntrySelector.FeeSettings()))!;

            Assert.AreEqual(XahauAmount.Native(10), fees.BaseFeeDrops);
            Assert.AreEqual(XahauAmount.Native(1_000_000), fees.ReserveBaseDrops);
            Assert.AreEqual(XahauAmount.Native(200_000), fees.ReserveIncrementDrops);
            Assert.IsNull(fees.BaseFee);
            Assert.IsNull(fees.ReserveBase);
        }

        /// <summary>A path on which XAH comes out twice.</summary>
        [TestMethod]
        public async Task TestIPath_ThatGoesThroughXahTwiceIsRefused()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party sender = parties[1];
            using Party receiver = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            foreach (Party holder in new[] { sender, receiver })
                await SendAsync(client, holder, new TrustSet { Account = holder.Address, LimitAmount = Usd(issuer, "100") });

            await SendAsync(
                client,
                sender,
                new Payment
                {
                    Account = sender.Address,
                    Destination = receiver.Address,
                    Amount = Usd(issuer, "1"),
                    SendMax = XahauAmount.Native(10_000_000),
                    Paths =
                    [
                        [
                            XahauPathStep.Create(null, "USD", issuer.Address),
                            XahauPathStep.Create(null, "XAH", null),
                            XahauPathStep.Create(null, "USD", issuer.Address),
                        ],
                    ],
                    TypeFlags = PaymentFlags.tfNoRippleDirect,
                },
                "temBAD_PATH_LOOP");
        }

        /// <summary>
        /// USD for EUR two ways: a dear offer between them, and two offers through XAH that are cheaper. The crossing takes
        /// the cheaper way first, removes what it used up and leaves the other.
        /// </summary>
        [TestMethod]
        public async Task TestIOfferCreate_CrossesThroughXahWhereThatIsCheaper()
        {
            Party[] parties = await PartiesAsync(5);
            using Party issuer = parties[0];
            using Party direct = parties[1];
            using Party buysUsd = parties[2];
            using Party sellsEur = parties[3];
            using Party taker = parties[4];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(
                client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            XahauAmount Eur(string value) => XahauAmount.Issued("EUR", issuer.Address, value);
            async Task HoldAsync(Party holder, XahauAmount amount)
            {
                await SendAsync(client, holder, new TrustSet
                {
                    Account = holder.Address,
                    LimitAmount = XahauAmount.Issued(amount.Currency!, issuer.Address, "1000"),
                });
                await SendAsync(
                    client, issuer, new Payment { Account = issuer.Address, Destination = holder.Address, Amount = amount });
            }
            await HoldAsync(direct, Eur("10"));
            await HoldAsync(sellsEur, Eur("10"));
            await HoldAsync(taker, Usd(issuer, "30"));
            await SendAsync(client, buysUsd, new TrustSet { Account = buysUsd.Address, LimitAmount = Usd(issuer, "100") });
            async Task<uint> PlaceAsync(Party maker, XahauAmount pays, XahauAmount gets)
                => (await SendAsync(
                    client, maker, new OfferCreate { Account = maker.Address, TakerPays = pays, TakerGets = gets }))!
                    .Sequence!.Value;
            // 10 EUR for 20 USD.
            uint dear = await PlaceAsync(direct, Usd(issuer, "20"), Eur("10"));
            // 10 XAH for 10 USD, and 10 EUR for 10 XAH: 1 EUR for 1 USD.
            uint first = await PlaceAsync(buysUsd, Usd(issuer, "10"), XahauAmount.Native(10_000_000));
            uint second = await PlaceAsync(sellsEur, XahauAmount.Native(10_000_000), Eur("10"));
            OfferCreate wish = new()
            {
                Account = taker.Address,
                TakerPays = Eur("10"),
                TakerGets = Usd(issuer, "10"),
                TypeFlags = OfferCreateFlags.tfFillOrKill,
            };
            async Task<OfferEntry?> OfferAsync(Party maker, uint sequence)
                => await EntryAsync<OfferEntry>(client, XahauLedgerEntrySelector.Offer(maker.Address, sequence));
            async Task<decimal> EurAsync(Party holder)
            {
                RippleStateEntry line = (await EntryAsync<RippleStateEntry>(
                    client, XahauLedgerEntrySelector.RippleState(holder.Address, issuer.Address, "EUR")))!;
                Assert.IsTrue(line.Balance!.TryGetDecimal(out decimal balance));
                return Math.Abs(balance);
            }

            await SendAsync(client, taker, wish);

            Assert.AreEqual(10m, await EurAsync(taker));
            Assert.AreEqual(20m, await HeldAsync(client, taker, issuer));
            Assert.IsNull(await OfferAsync(buysUsd, first));
            Assert.IsNull(await OfferAsync(sellsEur, second));
            Assert.IsNotNull(await OfferAsync(direct, dear), "The dear offer was not needed.");

            // Only the dear offer is left, which does not give this price.
            await SendAsync(client, taker, wish, "tecKILLED");
            Assert.AreEqual(10m, await EurAsync(taker));
        }

        /// <summary>Remarks go on any object that names an account as its own; an object takes 32.</summary>
        [TestMethod]
        public async Task TestISetRemarks_OnEveryKindOfObjectAndNoMoreThan32()
        {
            Party[] parties = await PartiesAsync(2);
            using Party owner = parties[0];
            using Party other = parties[1];
            using LedgerKey channelKey = LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), "ed25519");
            await using XahauClient client = await RpcStand.ConnectAsync();
            async Task<uint> SequenceAsync(XahauTransaction transaction)
                => (await SendAsync(client, owner, transaction))!.Sequence!.Value;
            uint offer = await SequenceAsync(new OfferCreate
            {
                Account = owner.Address,
                TakerPays = Usd(other, "1"),
                TakerGets = XahauAmount.Native(1),
            });
            uint check = await SequenceAsync(new CheckCreate
            {
                Account = owner.Address,
                Destination = other.Address,
                SendMax = XahauAmount.Native(1),
            });
            uint escrow = await SequenceAsync(new EscrowCreate
            {
                Account = owner.Address,
                Destination = other.Address,
                Amount = XahauAmount.Native(1),
                FinishAfter = (uint)RpcStand.LedgerNow + 3600,
            });
            uint channel = await SequenceAsync(new PaymentChannelCreate
            {
                Account = owner.Address,
                Destination = other.Address,
                Amount = XahauAmount.Native(1),
                SettleDelay = 60,
                PublicKey = channelKey.PublicKey,
            });
            uint ticket = await SequenceAsync(new TicketCreate { Account = owner.Address, TicketCount = 1 }) + 1;
            await SendAsync(client, owner, new DepositPreauth { Account = owner.Address, Authorize = other.Address });
            LedgerResponse ledger = (await RpcStand.CallAsync<LedgerResponse>(
                client, new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated })).Result;
            await SendAsync(client, owner, new OracleSet
            {
                Account = owner.Address,
                OracleDocumentId = 1,
                ProviderText = "provider",
                AssetClassText = "currency",
                LastUpdateTime = checked(ledger.Ledger!.CloseTime!.Value + 946_684_800),
                PriceDataSeries = [new PriceData { BaseAsset = "XAH", QuoteAsset = "USD", AssetPrice = 1 }],
            });
            Dictionary<string, string> objects = new()
            {
                ["offer"] = LedgerIds.Offer(owner.Address, offer),
                ["check"] = LedgerIds.Check(owner.Address, check),
                ["escrow"] = LedgerIds.Escrow(owner.Address, escrow),
                ["payment channel"] = LedgerIds.PayChannel(owner.Address, other.Address, channel),
                ["ticket"] = LedgerIds.Ticket(owner.Address, ticket),
                ["deposit preauthorization"] = LedgerIds.DepositPreauth(owner.Address, other.Address),
                ["oracle"] = LedgerIds.Oracle(owner.Address, 1),
            };

            foreach ((string kind, string id) in objects)
            {
                SetRemarks set = new() { Account = owner.Address, ObjectId = id, Remarks = [Remark.FromText("kind", kind)] };
                await SendAsync(client, other, set with { Account = other.Address }, "tecNO_PERMISSION");
                await SendAsync(client, owner, set);

                XahauLedgerEntry entry =
                    (await EntryAsync<XahauLedgerEntry>(client, XahauLedgerEntrySelector.Index(id)))!;
                Assert.AreEqual(kind, entry.Remarks!.Single().ValueText, kind);
            }

            string account = LedgerIds.AccountRoot(owner.Address);
            SetRemarks full = new()
            {
                Account = owner.Address,
                ObjectId = account,
                Remarks = Enumerable.Range(0, 32)
                    .Select(i => Remark.FromText(i.ToString("D2", CultureInfo.InvariantCulture), "v")).ToList(),
            };
            await SendAsync(client, owner, full);
            await SendAsync(client, owner, full with { Remarks = [Remark.FromText("32", "v")] }, "tecTOO_MANY_REMARKS");
            Assert.AreEqual(32, (await AccountAsync(client, owner)).Remarks!.Count);
        }

        /// <summary>The same signature with <c>n - s</c> in place of <c>s</c>, in DER.</summary>
        private static string OtherForm(string signature)
        {
            byte[] der = Convert.FromHexString(signature);
            int rLength = der[3];
            int sLength = der[5 + rLength];
            byte[] r = der[4..(4 + rLength)];
            BigInteger s = new(der.AsSpan(6 + rLength, sLength), isUnsigned: true, isBigEndian: true);
            BigInteger n = BigInteger.Parse(
                "00FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141", NumberStyles.HexNumber);
            // Signed, so that a high first bit gets the zero byte that DER asks for.
            byte[] other = (n - s).ToByteArray(isUnsigned: false, isBigEndian: true);

            byte[] result = [0x30, (byte)(4 + r.Length + other.Length), 0x02, (byte)r.Length, .. r, 0x02, (byte)other.Length, .. other];
            return Convert.ToHexString(result);
        }
    }
}
