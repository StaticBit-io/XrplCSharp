using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    /// <summary>
    /// The table of inner objects, and every nested class that transactions, metadata and ledger objects use against it.
    /// </summary>
    [TestClass]
    public class TestUInnerObjects
    {
        /// <summary>
        /// A memo has no format in <c>InnerObjectFormats.cpp</c>; <c>isMemoOkay</c> in <c>STTx.cpp</c> allows these three.
        /// </summary>
        private static readonly string[] MemoFields = { "MemoType", "MemoData", "MemoFormat" };

        private static ProtocolSources _sources = null!;

        [ClassInitialize]
        public static async Task ReadSources(TestContext context)
            => _sources = await ProtocolSources.ReadAsync(AppContext.BaseDirectory, CancellationToken.None);

        private static JsonObject Definitions() => JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();

        private static XahauInnerObjectTable Table => XahauInnerObjectTable.Current;

        [TestMethod]
        public void TestUInnerTable_IsWhatThePinnedSourcesGive()
            => Assert.AreEqual(
                InnerObjectTable.Generate(_sources, Definitions()).ToJson(),
                XahauProtocol.ReadResource("Xahau.Protocol.inner-objects.json").Replace("\r\n", "\n"),
                "Run Tools/XahauProtocol table.");

        [TestMethod]
        public void TestUInnerTable_KeepsWhatTheSourceMarks()
        {
            Assert.IsTrue(Table.Objects.Count > 25, $"Only {Table.Objects.Count} objects.");
            Assert.AreEqual(12, Table.ByName["Hook"].Fields.Count);
            Assert.AreEqual(XahauPresence.Default, Table.ByName["PriceData"].Fields.Single(f => f.Name == "Scale").Presence);
            Assert.AreEqual(XahauPresence.Required, Table.ByName["SignerEntry"].Fields[0].Presence);
        }

        [TestMethod]
        [DataRow("add(sfSigner.jsonName,", "addFormat(sfSigner.jsonName,", "addFormat")]
        [DataRow("sfSigner.getCode(),", "sfSignerEntry.getCode(),", "sfSignerEntry")]
        [DataRow("{sfTxnSignature, soeREQUIRED},", "{sfTxnSignature, soeSOMETIMES},", "soeSOMETIMES")]
        [DataRow("{sfTxnSignature, soeREQUIRED},", "{sfNoSuchField, soeOPTIONAL},", "NoSuchField")]
        [DataRow("InnerObjectFormats::getInstance()\n{", "InnerObjectFormats::getInstance()\n{\n    add(x);", "constructor")]
        public void TestUInnerGenerator_RefusesASourceItDoesNotUnderstand(string part, string replacement, string message)
        {
            string source = _sources.InnerObjectFormats;
            Assert.IsTrue(source.Contains(part), $"The source no longer has: {part}");

            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => InnerObjectTable.Generate(
                    _sources with { InnerObjectFormats = source.Replace(part, replacement) }, Definitions()));

            StringAssert.Contains(error.Message, message);
        }

        [TestMethod]
        public void TestUNestedClasses_HaveTheFieldsOfTheirInnerObjects()
        {
            Dictionary<string, string> types = FieldTypes();

            foreach (Type model in Nested())
            {
                foreach (string name in NamesOf(model))
                {
                    List<string> expected = name == "Memo"
                        ? MemoFields.ToList()
                        : Table.ByName.TryGetValue(name, out XahauInnerObjectFormat? format)
                            ? format.Fields.Select(field => field.Name).ToList()
                            : throw new AssertFailedException(
                                $"{model.Name} stands for no inner object '{name}'; name it with [InnerObject].");

                    CollectionAssert.AreEquivalent(
                        expected, Members(model).Select(member => member.Name).ToList(), $"{model.Name} as {name}");
                }
                foreach (JsonPropertyInfo member in Members(model))
                    AssertType(model, member, types[member.Name]);
            }
        }

        /// <summary>A list is wrapped in the name of the inner object; a single object stands under its own name.</summary>
        [TestMethod]
        public void TestUNestedClasses_StandUnderTheNamesOfTheirInnerObjects()
        {
            Dictionary<string, string> types = FieldTypes();

            foreach (Type owner in Roots().Concat(Nested()))
            {
                foreach (JsonPropertyInfo member in Members(owner))
                {
                    Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                    Type? element = ElementOf(type);
                    if (!IsNested(element ?? type))
                        continue;
                    string place = $"{owner.Name}.{member.Name}";
                    WrappedListAttribute? wrapped =
                        ((PropertyInfo)member.AttributeProvider!).GetCustomAttribute<WrappedListAttribute>();

                    Assert.AreEqual(element is null ? "STObject" : "STArray", types[member.Name], place);
                    Assert.AreEqual(element is not null, wrapped is not null, place);
                    CollectionAssert.Contains(
                        NamesOf(element ?? type).ToList(), wrapped?.Name ?? member.Name, place);
                }
            }
        }

        [TestMethod]
        public void TestUNestedClasses_AreFoundFromTheModels()
        {
            List<Type> nested = Nested().ToList();

            foreach (Type expected in new[]
                {
                    typeof(Memo), typeof(Signer), typeof(HookParameter), typeof(EmitDetails), typeof(HookExecution),
                    typeof(HookEmission), typeof(InstalledHook), typeof(HookGrant), typeof(Remark), typeof(TrustLineReward),
                })
            {
                CollectionAssert.Contains(nested, expected);
            }
        }

        private static Dictionary<string, string> FieldTypes()
            => Definitions()["FIELDS"]!.AsArray()
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());

        private static List<JsonPropertyInfo> Members(Type type)
            => XahauJsonOptions.Default.GetTypeInfo(type).Properties.Where(property => property.Set is not null).ToList();

        /// <summary>The classes that are read from a node as a whole, which the nested ones are parts of.</summary>
        private static IEnumerable<Type> Roots()
            => TransactionModels.All.Values
                .Concat(LedgerEntryModels.All.Values)
                .Append(typeof(XahauTransactionUnknown))
                .Append(typeof(XahauTransactionMetadata));

        /// <summary>Every nested class that a root reaches, and every one that names an inner object.</summary>
        private static IEnumerable<Type> Nested()
        {
            Queue<Type> pending = new(Roots());
            HashSet<Type> seen = new(pending);
            List<Type> nested = typeof(XahauTransactionResponse).Assembly.GetTypes()
                .Where(type => type.GetCustomAttribute<InnerObjectAttribute>() is not null)
                .ToList();
            foreach (Type named in nested)
            {
                if (seen.Add(named))
                    pending.Enqueue(named);
            }

            while (pending.TryDequeue(out Type? owner))
            {
                foreach (JsonPropertyInfo member in Members(owner))
                {
                    Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                    while (ElementOf(type) is Type element)
                        type = element;
                    if (IsNested(type) && seen.Add(type))
                    {
                        nested.Add(type);
                        pending.Enqueue(type);
                    }
                }
            }
            return nested;
        }

        private static Type? ElementOf(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? type.GetGenericArguments()[0]
                : null;

        /// <summary>Not the values, which have forms of their own, and not what is read as a whole.</summary>
        private static bool IsNested(Type type)
            => type.IsClass
                && type.Namespace?.StartsWith("Xahau.Models", StringComparison.Ordinal) == true
                && type != typeof(XahauAmount) && type != typeof(XahauIssue) && type != typeof(XahauPathStep)
                && type != typeof(XahauDeliveredAmount)
                && type != typeof(XahauTransactionMetadata) && type != typeof(AffectedNode) && type != typeof(LedgerEntryFields)
                && !typeof(XahauTransactionResponse).IsAssignableFrom(type)
                && !typeof(XahauLedgerEntry).IsAssignableFrom(type);

        private static IReadOnlyList<string> NamesOf(Type model)
            => model.GetCustomAttribute<InnerObjectAttribute>()?.Names ?? new[] { model.Name };

        private static void AssertType(Type model, JsonPropertyInfo member, string defined)
        {
            Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
            Type number = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
            Type? element = ElementOf(type);
            bool converted = member.CustomConverter is not null;
            bool fits = defined switch
            {
                "UInt8" => number == typeof(byte),
                "UInt16" => number == typeof(ushort),
                "UInt32" => number == typeof(uint),
                "UInt64" => (type == typeof(ulong) || type == typeof(long)) && converted,
                "Hash128" or "Hash160" or "Hash192" or "Hash256" or "AccountID" or "Currency" => type == typeof(string),
                "Blob" => type == typeof(string) || (type == typeof(byte[]) && converted),
                "Amount" => type == typeof(XahauAmount),
                "Issue" => type == typeof(XahauIssue),
                "Vector256" => element == typeof(string),
                "STArray" => element is { IsClass: true } || type == typeof(XahauRawJson),
                "STObject" => IsNested(type) || type == typeof(XahauRawJson),
                _ => false,
            };
            Assert.IsTrue(fits, $"{model.Name}.{member.Name} is {defined} but {type.Name}");
        }
    }
}
