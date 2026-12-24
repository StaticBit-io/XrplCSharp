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
        /// <summary>The nested classes of objects that <c>InnerObjectFormats.cpp</c> has no format for, and why.</summary>
        private static readonly Dictionary<string, string[]> WithoutFormat = new()
        {
            // Any object is a memo to the codec; isMemoOkay in STTx.cpp allows these three.
            ["Memo"] = new[] { "MemoType", "MemoData", "MemoFormat" },
            // SetManifest carries the manifest as an object, whose template is in deserializeManifest of Manifest.cpp.
            ["Manifest"] = new[]
            {
                "PublicKey", "MasterSignature", "Sequence", "Version", "Domain", "SigningPubKey", "Signature",
            },
        };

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
            Dictionary<string, string> types = MemberTypes.Defined();
            List<string> wrong = new();

            foreach (Type model in Nested())
            {
                InnerObjectAttribute? named = model.GetCustomAttribute<InnerObjectAttribute>();
                string[] without = named?.Without ?? Array.Empty<string>();
                Assert.AreEqual(
                    without.Length > 0, !string.IsNullOrEmpty(named?.Because), $"{model.Name}: Without and Because go together.");
                foreach (string name in NamesOf(model))
                {
                    List<string> fields = WithoutFormat.TryGetValue(name, out string[]? listed)
                        ? listed.ToList()
                        : Table.ByName.TryGetValue(name, out XahauInnerObjectFormat? format)
                            ? format.Fields.Select(field => field.Name).ToList()
                            : throw new AssertFailedException(
                                $"{model.Name} stands for no inner object '{name}'; name it with [InnerObject].");

                    CollectionAssert.IsSubsetOf(without, fields, $"{model.Name} leaves out what {name} does not have.");
                    CollectionAssert.AreEquivalent(
                        fields.Except(without).ToList(),
                        Members(model).Select(member => member.Name).ToList(),
                        $"{model.Name} as {name}");
                }
                MemberTypes.Check(model, Members(model), types, wrong);
            }
            Assert.AreEqual("", string.Join('\n', wrong));
        }

        /// <summary>An exception that no class needs would hide the next class of that name.</summary>
        [TestMethod]
        public void TestUExceptions_EachIsNeededByANestedClass()
            => CollectionAssert.IsSubsetOf(
                WithoutFormat.Keys.ToList(),
                Nested().SelectMany(NamesOf).ToList(),
                "No class is found for one of: " + string.Join(", ", WithoutFormat.Keys));

        /// <summary>A list is wrapped in the name of the inner object; a single object stands under its own name.</summary>
        [TestMethod]
        public void TestUNestedClasses_StandUnderTheNamesOfTheirInnerObjects()
        {
            Dictionary<string, string> types = MemberTypes.Defined();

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
    }
}
