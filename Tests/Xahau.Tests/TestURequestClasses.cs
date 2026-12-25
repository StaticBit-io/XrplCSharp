using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>
    /// What holds for every class with which a user makes a transaction. A new class needs its samples, see
    /// <see cref="RequestSamplesAttribute"/>, and its line taken out of <see cref="WithoutClass"/>; nothing else here.
    /// </summary>
    [TestClass]
    public class TestURequestClasses
    {
        /// <summary>The types a user can sign that have no class yet. The change that adds one removes the type here.</summary>
        private const string WithoutClass =
            """
            OfferCreate OfferCancel OracleSet OracleDelete
            EscrowCreate EscrowFinish EscrowCancel PaymentChannelCreate PaymentChannelFund PaymentChannelClaim
            CheckCreate CheckCash CheckCancel
            SetHook Import ClaimReward CronSet SetRemarks
            """;

        /// <summary>The fields of every transaction that the classes do not offer, with the reason.</summary>
        private static readonly Dictionary<string, string> CommonNotOffered = new()
        {
            ["SigningPubKey"] = "the wallet writes it",
            ["TxnSignature"] = "the wallet writes it",
            ["Signers"] = "the wallet writes it",
            ["PreviousTxnID"] = "an old form of AccountTxnID",
            ["OperationLimit"] = "for transactions of the XRP Ledger that are to be imported",
            ["EmitDetails"] = "refused by the wallet on every network",
            ["FirstLedgerSequence"] = "refused by the wallet on every network",
            ["JsonTxDelta"] = "refused by the wallet on every network",
            ["HookName"] = "amendment NamedHooks",
            ["Time"] = "amendment JsonTx",
        };

        /// <summary>
        /// The fields of single types that the classes do not offer. What begins with "amendment" is looked up in
        /// <c>source.json</c>, so the test fails when the network enables it.
        /// </summary>
        private static readonly Dictionary<string, string> NotOffered = new()
        {
            ["Payment.CredentialIDs"] = "amendment Credentials",
            ["DepositPreauth.AuthorizeCredentials"] = "amendment Credentials",
            ["DepositPreauth.UnauthorizeCredentials"] = "amendment Credentials",
            ["Clawback.Holder"] = "amendment MPTokensV1",
            // SetAccount.cpp: without the amendment the node ignores it and takes the fee.
            ["AccountSet.NFTokenMinter"] = "amendment NonFungibleTokensV1",
            ["AccountSet.WalletSize"] = "no code of the node reads it",
        };

        /// <summary>Members that are <c>required</c> although the table calls the field optional.</summary>
        private static readonly HashSet<string> RequiredByRule = new()
        {
            // SetTrust.cpp:96: without it the node reads zero XAH and refuses that.
            "TrustSet.LimitAmount",
            // Leaving it out removes the key, so the caller has to say null.
            "SetRegularKey.RegularKey",
            // Leaving it out removes the one buyer of an offer there is, so the caller has to say null.
            "URITokenCreateSellOffer.Destination",
        };

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "ed25519");
        private static readonly XahauWallet Wallet = new(Key, XahauNetwork.Mainnet);

        /// <summary>The members that every class has. They are on a class that has few of its own.</summary>
        [RequestSamples]
        private static readonly IReadOnlyList<XahauTransaction> CommonSamples =
        [
            new TicketCreate
            {
                Account = Key.DerivedAddress,
                TicketCount = 3,
                Fee = XahauAmount.Native(100),
                Sequence = 7,
                LastLedgerSequence = 900,
                NetworkId = 21337,
                Flags = 0,
                AccountTxnId = WalletTransactions.Hash,
                SourceTag = uint.MaxValue,
                Memos = [new Memo { MemoType = "612F62", MemoData = "00FF", MemoFormat = "63" }, new Memo { MemoData = "" }],
                HookParameters = [new HookParameter { HookParameterName = "4E", HookParameterValue = "56" }],
            },
            new TicketCreate { Account = Key.DerivedAddress, TicketCount = 250, Sequence = 0, TicketSequence = 5 },
        ];

        private static XahauTransactionFormat Format(Type model) => XahauTransactionTable.Current.ByName[model.Name];

        private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        [TestMethod]
        public void TestUTypes_EachThatAUserSignsHasAClassOrIsListed()
            => CollectionAssert.AreEquivalent(
                XahauTransactionTable.Current.Types
                    .Where(type => type.Category == XahauCategory.Signable)
                    .Select(type => type.Name)
                    .ToList(),
                Words(WithoutClass).Concat(RequestSamples.Classes.Select(model => model.Name)).ToList());

        [TestMethod]
        public void TestUClasses_AreSealedAndNamedAfterTheirType()
        {
            foreach (Type model in RequestSamples.Classes)
            {
                Assert.IsTrue(model.IsSealed, model.Name);
                Assert.IsTrue(model.IsPublic, model.Name);
                Assert.AreEqual(model.Name, RequestSamples.Empty(model).TransactionType.ToString());
            }
        }

        [TestMethod]
        public void TestUClasses_HaveTheFieldsOfTheTable()
        {
            List<string> wrong = new();
            Compare("every type", XahauTransactionTable.Current.CommonFields, typeof(XahauTransaction), CommonNotOffered.Keys);
            foreach (Type model in RequestSamples.Classes)
            {
                string prefix = model.Name + ".";
                Compare(model.Name, Format(model).Fields, model, NotOffered.Keys
                    .Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Select(name => name[prefix.Length..]));
            }
            Assert.AreEqual("", string.Join('\n', wrong));

            void Compare(string owner, IEnumerable<XahauField> table, Type model, IEnumerable<string> left)
            {
                List<string> fields = table.Select(field => field.Name).ToList();
                List<string> offered = MemberTypes.Own(model).Select(member => member.Name).ToList();
                List<string> expected = fields.Except(left).ToList();
                wrong.AddRange(expected.Except(offered).Select(name => $"{owner} lacks {name}."));
                wrong.AddRange(offered.Except(expected).Select(name => $"{owner} should not have {name}."));
                wrong.AddRange(left.Except(fields).Select(name => $"{owner}: {name} is listed and not in the table."));
            }
        }

        /// <summary>Red when the network enables an amendment: then the field has to be offered.</summary>
        [TestMethod]
        public void TestUFieldsNotOffered_StillWaitForTheirAmendment()
        {
            const string amendment = "amendment ";
            foreach ((string field, string reason) in CommonNotOffered.Concat(NotOffered))
            {
                if (!reason.StartsWith(amendment, StringComparison.Ordinal))
                    continue;
                string name = reason[amendment.Length..];
                XahauAmendment? found = XahauSource.Current.Amendments.SingleOrDefault(known => known.Name == name);
                // An amendment that this release does not support yet is not in source.json.
                Assert.IsTrue(found is not null || TransactionShape.AwaitedAmendments.Contains(name), $"{name} is misspelt.");
                Assert.IsFalse(found is { Enabled: true } or { Retired: true }, $"{field}: {name} is enabled.");
            }
        }

        [TestMethod]
        public void TestUClasses_HaveTheTypesOfTheDefinitions()
        {
            Dictionary<string, string> fields = MemberTypes.Defined();
            List<string> wrong = new();
            foreach (Type model in RequestSamples.Classes.Append(typeof(XahauTransaction)))
            {
                MemberTypes.Check(
                    model, MemberTypes.Own(model).Where(member => member.Name != "TransactionType"), fields, wrong);
            }
            Assert.AreEqual("", string.Join('\n', wrong));
        }

        /// <summary>What the compiler asks for is what the node asks for, except for what others fill in.</summary>
        [TestMethod]
        public void TestUClasses_RequireWhatTheTableRequires()
        {
            List<string> expected = RequiredByRule.Append("XahauTransaction.Account")
                .Concat(RequestSamples.Classes.SelectMany(model => Format(model).Fields
                    .Where(field => field.Presence == XahauPresence.Required).Select(field => $"{model.Name}.{field.Name}")))
                .ToList();
            List<string> actual = RequestSamples.Classes.Append(typeof(XahauTransaction))
                .SelectMany(model => MemberTypes.Own(model)
                    .Where(member => member.IsRequired).Select(member => $"{model.Name}.{member.Name}"))
                .ToList();

            CollectionAssert.AreEquivalent(expected, actual, string.Join(' ', actual));
        }

        /// <summary>All members can be set in an initializer and by <c>with</c>, and not later.</summary>
        [TestMethod]
        public void TestUClasses_CannotBeChanged()
        {
            List<string> wrong = new();
            foreach (PropertyInfo property in RequestSamples.Classes.Append(typeof(XahauTransaction))
                .SelectMany(model => model.GetProperties(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)))
            {
                bool isInit = property.SetMethod?.ReturnParameter.GetRequiredCustomModifiers()
                    .Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)) == true;
                if (isInit == (property.Name == nameof(XahauTransaction.TransactionType)))
                    wrong.Add($"{property.DeclaringType!.Name}.{property.Name}");
            }
            Assert.AreEqual("", string.Join(' ', wrong));
        }

        /// <summary>Another assembly cannot override an internal member, so it cannot derive a class at all.</summary>
        [TestMethod]
        public void TestUBaseClass_IsClosed()
            => Assert.IsTrue(typeof(XahauTransaction)
                .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Any(method => method is { IsAbstract: true, IsAssembly: true }));

        /// <summary>The classes do not know every field, so reading into them could lose one without a word.</summary>
        [TestMethod]
        public void TestUReadingJsonIntoAClass_ThrowsWithAdvice()
        {
            foreach (XahauTransaction sample in RequestSamples.All)
            {
                foreach (JsonSerializerOptions options in new[] { XahauJsonOptions.Default, new JsonSerializerOptions() })
                {
                    NotSupportedException refused = Assert.ThrowsExactly<NotSupportedException>(
                        () => JsonSerializer.Deserialize(sample.ToString(), sample.GetType(), options), sample.GetType().Name);
                    StringAssert.Contains(refused.Message, nameof(JsonObject));
                }
                Assert.ThrowsExactly<NotSupportedException>(() => JsonSerializer.Deserialize<XahauTransaction>(sample.ToString()));
            }
        }

        [TestMethod]
        public void TestUFlags_AreTheNumberByName()
        {
            foreach (Type model in RequestSamples.Classes)
            {
                PropertyInfo? property = model.GetProperty("TypeFlags");
                PropertyInfo? reading = Response(model).GetProperty("TypeFlags");
                Assert.AreEqual(Format(model).Flags.Count > 0, property is not null, model.Name);
                Assert.AreEqual(reading?.PropertyType, property?.PropertyType, model.Name);
                if (property is null)
                    continue;

                Assert.IsNotNull(property.GetCustomAttribute<JsonIgnoreAttribute>(), $"{model.Name}: Flags is the member.");
                Type enumeration = Nullable.GetUnderlyingType(property.PropertyType)!;
                foreach (uint value in Format(model).Flags.Values.Append(0x00000001u))
                {
                    XahauTransaction transaction = RequestSamples.Empty(model);
                    property.SetValue(transaction, Enum.ToObject(enumeration, value));
                    Assert.AreEqual(value, transaction.Flags, model.Name);
                    Assert.AreEqual(
                        value, Convert.ToUInt32(property.GetValue(transaction with { }), CultureInfo.InvariantCulture), model.Name);
                }
            }
        }

        /// <summary>Whatever is written counts as given, so autofill would leave a 0 or a null as it is.</summary>
        [TestMethod]
        public void TestUWhatIsNotSet_IsNotWritten()
        {
            foreach (Type model in RequestSamples.Classes)
            {
                // A required number cannot be left out by anybody who uses the compiler.
                List<string> expected = MemberTypes.Own(model)
                    .Where(member => member.PropertyType.IsValueType && Nullable.GetUnderlyingType(member.PropertyType) is null)
                    .Select(member => member.Name)
                    .Append("TransactionType")
                    .ToList();

                CollectionAssert.AreEquivalent(
                    expected, RequestSamples.Empty(model).ToJson().Select(member => member.Key).ToList(), model.Name);
            }
        }

        [TestMethod]
        public void TestUSamples_SetEveryMember()
        {
            List<string> missing = new();
            foreach (Type model in RequestSamples.Classes)
            {
                List<XahauTransaction> samples = RequestSamples.All.Where(sample => sample.GetType() == model).ToList();
                missing.AddRange(MemberTypes.Own(model)
                    .Where(member => samples.All(sample => member.Value(sample) is null) || samples.Count == 0)
                    .Select(member => $"{model.Name}.{member.Name}"));
            }
            missing.AddRange(MemberTypes.Own(typeof(XahauTransaction))
                .Where(member => RequestSamples.All.All(sample => member.Value(sample) is null))
                .Select(member => member.Name));
            Assert.AreEqual("", string.Join(' ', missing), "No sample sets these.");
        }

        [TestMethod]
        public void TestUSamples_AreSignedAndReadBackWithEqualValues()
        {
            List<string> wrong = new();
            foreach (XahauTransaction sample in RequestSamples.All)
            {
                XahauTransaction complete = sample with
                {
                    NetworkId = 21337,
                    Sequence = sample.Sequence ?? 7,
                    Fee = sample.Fee ?? XahauAmount.Native(12),
                };
                XahauSignature signed = Wallet.Sign(complete);
                XahauTransactionResponse read = JsonSerializer.Deserialize<XahauTransactionResponse>(
                    new JsonObject { ["tx_blob"] = signed.Blob }.ToJsonString(), XahauJsonOptions.Default)!;

                string name = sample.GetType().Name;
                Assert.AreEqual(Response(sample.GetType()), read.GetType());
                Assert.AreEqual(signed.Hash, read.Hash, name);
                Assert.AreEqual(Key.PublicKey, read.SigningPubKey, ignoreCase: true, name);
                foreach (JsonPropertyInfo member in RequestSamples.Members(sample.GetType()))
                {
                    PropertyInfo property = (PropertyInfo)member.AttributeProvider!;
                    PropertyInfo? counterpart = read.GetType().GetProperty(property.Name);
                    if (counterpart is null)
                        wrong.Add($"{read.GetType().Name} has no {property.Name}.");
                    else if (!Same(property.GetValue(complete), counterpart.GetValue(read)))
                        wrong.Add($"{name}.{property.Name}: {property.GetValue(complete)} became {counterpart.GetValue(read)}.");
                }
            }
            Assert.AreEqual("", string.Join('\n', wrong));
        }

        [TestMethod]
        public void TestUWithFilled_ChangesTheFourFieldsOfACopy()
        {
            XahauFilledFields fields = new(21338, 77, 99, XahauAmount.Native(55));
            foreach (XahauTransaction sample in RequestSamples.All)
            {
                string name = sample.GetType().Name;
                string before = sample.ToJson().ToJsonString();
                JsonObject expected = sample.ToJson();
                expected["NetworkID"] = 21338;
                expected["Sequence"] = 77;
                expected["LastLedgerSequence"] = 99;
                expected["Fee"] = "55";

                IXahauTransaction filled = ((IXahauTransaction)sample).WithFilled(fields);

                Assert.AreNotSame<object>(sample, filled, name);
                Assert.AreEqual(sample.GetType(), filled.GetType());
                Assert.IsTrue(
                    JsonNode.DeepEquals(JsonNode.Parse(expected.ToJsonString()), filled.ToJson()),
                    $"{expected.ToJsonString()}\n{filled.ToJson().ToJsonString()}");
                Assert.AreEqual(before, sample.ToJson().ToJsonString(), $"{name} itself was changed.");
            }
        }

        [TestMethod]
        public void TestUJson_IsAnObjectOfItsOwnAndTheText()
        {
            foreach (XahauTransaction sample in RequestSamples.All)
            {
                string before = sample.ToString();
                JsonObject json = sample.ToJson();
                Assert.AreEqual(before, json.ToJsonString());

                json["Account"] = "changed";
                foreach (JsonNode? value in json.Select(member => member.Value).ToList())
                    (value as JsonArray)?.Clear();

                Assert.AreEqual(before, sample.ToString());
            }
        }

        /// <summary>The samples lack the fields that autofill supplies, and that is no mistake yet.</summary>
        [TestMethod]
        public void TestUSamples_PassTheCheckWithoutAKey()
        {
            foreach (XahauTransaction sample in RequestSamples.All)
            {
                XahauWallet.Check(sample, XahauNetwork.Mainnet);
                XahauWallet.Check(sample.ToJson(), XahauNetwork.Mainnet);
                XahauWallet.Check(WalletTransactions.Dictionary(sample.ToJson()), XahauNetwork.Mainnet);
            }
        }

        private static Type Response(Type model)
            => TransactionModels.All[Enum.Parse<XahauTransactionType>(model.Name)];

        private static bool Same(object? sent, object? read)
        {
            if (sent is null || read is null)
                return sent is null && read is null;
            if (sent is IEnumerable items and not string)
            {
                List<object?> left = items.Cast<object?>().ToList();
                List<object?> right = ((IEnumerable)read).Cast<object?>().ToList();
                return left.Count == right.Count && left.Zip(right).All(pair => Same(pair.First, pair.Second));
            }
            // The nested classes, such as Memo, have no equality.
            return typeof(IEquatable<>).MakeGenericType(sent.GetType()).IsInstanceOfType(sent)
                ? sent.Equals(read)
                : JsonSerializer.Serialize(sent) == JsonSerializer.Serialize(read, sent.GetType());
        }
    }
}
