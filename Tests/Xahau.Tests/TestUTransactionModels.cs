using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>Which transaction types have a class, and that every class reads and writes what the network has.</summary>
    [TestClass]
    public class TestUTransactionModels
    {
        /// <summary>
        /// The types that are read as unknown. The change that adds a class removes the type here. In the end only those
        /// stay whose amendment is not enabled (design, section 7).
        /// </summary>
        private const string ReadAsUnknown =
            """
            NFTokenMint NFTokenBurn NFTokenCreateOffer NFTokenCancelOffer NFTokenAcceptOffer
            NFTokenModify AMMClawback AMMCreate AMMDeposit AMMWithdraw AMMVote AMMBid AMMDelete
            XChainCreateClaimID XChainCommit XChainClaim XChainAccountCreateCommit XChainAddClaimAttestation
            XChainAddAccountCreateAttestation XChainModifyBridge XChainCreateBridge DIDSet DIDDelete
            LedgerStateFix MPTokenIssuanceCreate MPTokenIssuanceDestroy MPTokenIssuanceSet MPTokenAuthorize
            CredentialCreate CredentialAccept CredentialDelete PermissionedDomainSet PermissionedDomainDelete
            """;

        private static Dictionary<string, int> Defined()
            => JsonNode.Parse(XahauProtocol.DefinitionsJson)!["TRANSACTION_TYPES"]!.AsObject()
                .Where(type => type.Key != "Invalid")
                .ToDictionary(type => type.Key, type => type.Value!.GetValue<int>());

        [TestMethod]
        public void TestUTypes_AreThoseOfTheDefinitions()
        {
            Dictionary<string, int> listed = Enum.GetValues<XahauTransactionType>()
                .Where(type => type != XahauTransactionType.Unknown)
                .ToDictionary(type => type.ToString(), type => (int)type);

            CollectionAssert.AreEquivalent(Defined().ToList(), listed.ToList());
        }

        [TestMethod]
        public void TestUTypes_EachHasAClassOrIsListedAsUnknown()
        {
            List<string> unknown = ReadAsUnknown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            List<string> withClass = TransactionModels.All.Keys.Select(type => type.ToString()).ToList();

            CollectionAssert.AreEquivalent(
                Defined().Keys.ToList(),
                unknown.Concat(withClass).ToList(),
                "Neither with a class nor listed: " + string.Join(", ", Defined().Keys.Except(unknown).Except(withClass))
                    + "; both: " + string.Join(", ", unknown.Intersect(withClass)));
        }

        [TestMethod]
        public void TestUTypes_ReadAsUnknownAreThoseWhoseAmendmentIsNotEnabled()
            => CollectionAssert.AreEquivalent(
                XahauTransactionTable.Current.ByName.Values
                    .Where(format => format.Category == XahauCategory.Unknown)
                    .Select(format => format.Name)
                    .ToList(),
                ReadAsUnknown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList());

        [TestMethod]
        public void TestUClasses_AreAllRegistered()
        {
            List<Type> classes = typeof(XahauTransactionResponse).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(XahauTransactionResponse)) && !type.IsAbstract)
                .Where(type => type != typeof(XahauTransactionUnknown))
                .ToList();

            CollectionAssert.AreEquivalent(
                classes, TransactionModels.All.Values.ToList(), "A class needs its line in TransactionModels.");
        }

        [TestMethod]
        public void TestUClasses_AreNamedAfterTheirTypeAndHaveAContract()
        {
            foreach ((XahauTransactionType type, Type model) in TransactionModels.All)
            {
                Assert.AreEqual($"{type}Response", model.Name);
                // The serializer finds two properties for one name, or a converter for another type, only now.
                Assert.IsNotNull(XahauJsonOptions.Default.GetTypeInfo(model));
            }
        }

        /// <summary>
        /// The only test of the members of types that have no vector: a field that is missing or misspelt in a class
        /// would be read as an unknown member and nowhere else.
        /// </summary>
        [TestMethod]
        public void TestUClasses_HaveTheFieldsOfTheTable()
        {
            foreach ((XahauTransactionType type, Type model) in TransactionModels.All)
            {
                List<string> expected = Format(type).Fields.Select(field => field.Name).ToList();
                List<string> actual = OwnJsonNames(model).ToList();

                CollectionAssert.AreEquivalent(
                    expected, actual, $"{type}: table {string.Join(' ', expected)}; class {string.Join(' ', actual)}");
            }
        }

        /// <summary>
        /// A type with flags of its own has them as <c>TypeFlags</c>: the names of the table, and the universal flags
        /// whose bit the type does not use for something else.
        /// </summary>
        [TestMethod]
        public void TestUClasses_HaveTheFlagsOfTheTable()
        {
            foreach ((XahauTransactionType type, Type model) in TransactionModels.All)
            {
                IReadOnlyDictionary<string, uint> flags = Format(type).Flags;
                PropertyInfo? property = model.GetProperty("TypeFlags");
                if (flags.Count == 0)
                {
                    Assert.IsNull(property, $"{type} has no flags.");
                    continue;
                }

                Assert.IsNotNull(property, $"{type} has flags.");
                Assert.IsNotNull(property.GetCustomAttribute<JsonIgnoreAttribute>(), $"{type}: Flags is the member.");
                Type enumeration = Nullable.GetUnderlyingType(property.PropertyType)!;
                Assert.IsNotNull(enumeration.GetCustomAttribute<FlagsAttribute>(), type.ToString());
                Dictionary<string, uint> expected = new(flags) { ["None"] = 0 };
                foreach ((string name, uint value) in XahauTransactionTable.Current.UniversalFlags)
                {
                    if (!flags.Values.Contains(value))
                        expected[name] = value;
                }
                AssertSameNames(expected, enumeration);
            }
        }

        /// <summary>The numbers of <c>SetFlag</c> and <c>ClearFlag</c> are an enumeration, not bits.</summary>
        [TestMethod]
        public void TestUClasses_HaveTheSetFlagValuesOfTheTable()
        {
            foreach ((XahauTransactionType type, Type model) in TransactionModels.All)
            {
                IReadOnlyDictionary<string, uint> values = Format(type).SetFlagValues;
                if (values.Count == 0)
                    continue;
                foreach (string member in new[] { "SetFlag", "ClearFlag" })
                {
                    Type enumeration = Nullable.GetUnderlyingType(model.GetProperty(member)!.PropertyType)!;
                    Assert.IsTrue(enumeration.IsEnum, $"{type}.{member}");
                    AssertSameNames(values.ToDictionary(), enumeration);
                }
            }
        }

        /// <summary>
        /// A round trip does not show a property that is too wide or too narrow for its field, because the samples have
        /// small values. So the type of each property is compared with that of the field in the definitions, in the nested
        /// objects too.
        /// </summary>
        [TestMethod]
        public void TestUClasses_HaveTheTypesOfTheDefinitions()
        {
            Dictionary<string, string> fields = JsonNode.Parse(XahauProtocol.DefinitionsJson)!["FIELDS"]!.AsArray()
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());
            List<string> wrong = new();

            foreach (Type model in TransactionModels.All.Values)
                CheckTypes(model, fields, wrong);

            Assert.AreEqual("", string.Join('\n', wrong));
        }

        private static void CheckTypes(Type model, Dictionary<string, string> fields, List<string> wrong)
        {
            foreach (JsonPropertyInfo json in OwnProperties(model))
            {
                PropertyInfo property = (PropertyInfo)json.AttributeProvider!;
                string where = $"{model.Name}.{property.Name}";
                if (!fields.TryGetValue(json.Name, out string? field))
                {
                    wrong.Add($"{where}: the definitions have no field {json.Name}.");
                    continue;
                }

                JsonConverterAttribute? attribute = property.GetCustomAttribute<JsonConverterAttribute>();
                Type? value = Nullable.GetUnderlyingType(property.PropertyType);
                bool nullable = value is not null
                    || (!property.PropertyType.IsValueType
                        && new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable);
                Type type = value ?? property.PropertyType;
                Type? item = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                    ? type.GetGenericArguments()[0]
                    : null;

                bool right = field switch
                {
                    "UInt8" => type == typeof(byte),
                    "UInt16" => type == typeof(ushort),
                    // The numbered settings of AccountSet are enumerations.
                    "UInt32" => type == typeof(uint) || (type.IsEnum && Enum.GetUnderlyingType(type) == typeof(uint)),
                    "UInt64" => type == typeof(ulong),
                    "Hash128" or "Hash160" or "Hash256" or "Blob" or "AccountID" or "Currency" => type == typeof(string),
                    "Amount" => type == typeof(XahauAmount),
                    "Issue" => type == typeof(XahauIssue),
                    "PathSet" => type == typeof(IReadOnlyList<IReadOnlyList<XahauPathStep>>),
                    "Vector256" => type == typeof(IReadOnlyList<string>),
                    "STArray" => item is not null && IsNestedObject(item),
                    "STObject" => IsNestedObject(type),
                    _ => false,
                };
                bool converted = field switch
                {
                    "UInt64" => attribute?.ConverterType == typeof(HexUInt64Converter),
                    "STArray" => attribute is WrappedListAttribute,
                    _ => attribute is null,
                };

                if (!right || !nullable || !converted)
                {
                    wrong.Add(
                        $"{where}: a {field} field as {property.PropertyType}, "
                            + $"{(nullable ? "nullable" : "not nullable")}, {attribute?.GetType().Name ?? "no"} converter.");
                }
                else if (field is "STArray" or "STObject")
                {
                    CheckTypes(item ?? type, fields, wrong);
                }
            }
        }

        /// <summary>A class of the library for what is inside a field of a transaction.</summary>
        private static bool IsNestedObject(Type type)
            => type.IsClass && type.IsSealed && type != typeof(string) && type.Assembly == typeof(XahauAmount).Assembly;

        [TestMethod]
        public void TestUClasses_HaveAVectorOrASample()
        {
            HashSet<XahauTransactionType> covered = NetworkVectors.Transactions
                .Select(vector => Enum.Parse<XahauTransactionType>(vector.Type))
                .Concat(TransactionSamples.All.Select(sample => sample.Type))
                .ToHashSet();

            Assert.AreEqual(
                "",
                string.Join(' ', TransactionModels.All.Keys.Where(type => !covered.Contains(type))),
                "These classes have neither a vector nor a sample; see TransactionSamplesAttribute.");
        }

        private static XahauTransactionFormat Format(XahauTransactionType type)
            => XahauTransactionTable.Current.ByName[type.ToString()];

        private static void AssertSameNames(Dictionary<string, uint> expected, Type enumeration)
        {
            Assert.AreEqual(typeof(uint), Enum.GetUnderlyingType(enumeration), enumeration.Name);
            Dictionary<string, uint> actual = Enum.GetNames(enumeration).ToDictionary(
                name => name,
                name => Convert.ToUInt32(Enum.Parse(enumeration, name), CultureInfo.InvariantCulture));
            CollectionAssert.AreEquivalent(expected.ToList(), actual.ToList(), enumeration.Name);
        }

        /// <summary>The members that a class adds to those of every transaction.</summary>
        private static IEnumerable<string> OwnJsonNames(Type model) => OwnProperties(model).Select(property => property.Name);

        private static IEnumerable<JsonPropertyInfo> OwnProperties(Type model)
            => XahauJsonOptions.Default.GetTypeInfo(model).Properties
                // The other names that a node has for a member belong to properties that are not public.
                .Where(property => property.AttributeProvider is PropertyInfo { GetMethod.IsPublic: true } member
                    && member.DeclaringType == model
                    && member.GetCustomAttribute<JsonIgnoreAttribute>() is null);

        /// <summary>A class gets this test with its registration: it has no part for single types.</summary>
        [TestMethod]
        public void TestUVectors_ReadIntoTheirClassAndWriteBack()
        {
            foreach (NetworkVector vector in NetworkVectors.Transactions)
            {
                List<string> unknownMembers = new();
                XahauTransactionResponse transaction = JsonSerializer.Deserialize<XahauTransactionResponse>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;

                XahauTransactionType type = Enum.Parse<XahauTransactionType>(vector.Type);
                bool hasClass = TransactionModels.All.TryGetValue(type, out Type? model);
                Assert.AreEqual(type, transaction.TransactionType, vector.ToString());
                Assert.AreEqual(hasClass ? model : typeof(XahauTransactionUnknown), transaction.GetType(), vector.ToString());
                Assert.AreEqual(
                    hasClass ? "" : $"TransactionType={vector.Type}", string.Join(", ", unknownMembers), vector.ToString());
                Assert.IsNull((transaction as XahauTransactionUnknown)?.DecodeError, vector.ToString());

                string written = JsonSerializer.Serialize(transaction, XahauJsonOptions.Default);
                NetworkVectors.AssertSameFields(vector.Json, written, vector.ToString());
                if (hasClass)
                    Assert.AreEqual(vector.Blob, XahauBinary.Encode(transaction), vector.ToString());
            }
        }
    }
}
