using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>That every ledger entry type has a class, and that the classes read and write what the network has.</summary>
    [TestClass]
    public class TestULedgerEntryModels
    {
        /// <summary>What the RPC puts beside the fields of an object.</summary>
        private static readonly Dictionary<string, string[]> AddedByRpc = new()
        {
            ["AccountRoot"] = new[] { "urlgravatar", "signer_lists" },
        };

        private static XahauLedgerEntryTable Table => XahauLedgerEntryTable.Current;

        private static readonly Lazy<IReadOnlyList<(string Type, string Index, string Blob, string Json)>> Entries = new(() =>
            JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "entry.json")))!.AsArray()
                .Select(line => (
                    line!["type"]!.GetValue<string>(),
                    line["hash"]!.GetValue<string>(),
                    line["blob"]!.GetValue<string>(),
                    line["json"]!.ToJsonString()))
                .ToList());

        private static XahauLedgerEntry Entry(string json) => NetworkVectors.Read<XahauLedgerEntry>(json);

        /// <summary>Written as the base class, which is what writes an unknown object with all it was read from.</summary>
        private static string Write(XahauLedgerEntry entry) => JsonSerializer.Serialize(entry, XahauJsonOptions.Default);

        private static List<JsonPropertyInfo> Members(Type type)
            => XahauJsonOptions.Default.GetTypeInfo(type).Properties.Where(property => property.Set is not null).ToList();

        [TestMethod]
        public void TestUEntryTypes_AreThoseOfTheDefinitions()
        {
            Dictionary<string, int> listed = Enum.GetValues<XahauLedgerEntryType>()
                .Where(type => type != XahauLedgerEntryType.Unknown)
                .ToDictionary(type => type.ToString(), type => (int)type);

            CollectionAssert.AreEquivalent(Table.Types.ToDictionary(t => t.Name, t => t.Code).ToList(), listed.ToList());
        }

        [TestMethod]
        public void TestUEntryClasses_AreThoseOfTheTypesThatCanExist()
        {
            CollectionAssert.AreEquivalent(
                Table.Types.Where(type => type.Amendment == null).Select(type => type.Name).ToList(),
                LedgerEntryModels.All.Keys.Select(type => type.ToString()).ToList());
        }

        [TestMethod]
        public void TestUEntryClasses_AreAllRegisteredAndNamedAfterTheirType()
        {
            List<Type> classes = typeof(XahauLedgerEntry).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(XahauLedgerEntry)) && !type.IsAbstract)
                .Where(type => type != typeof(XahauLedgerEntryUnknown))
                .ToList();

            CollectionAssert.AreEquivalent(
                classes, LedgerEntryModels.All.Values.ToList(), "A class needs its line in LedgerEntryModels.");
            foreach ((XahauLedgerEntryType type, Type model) in LedgerEntryModels.All)
                Assert.AreEqual($"{type}Entry", model.Name);
        }

        [TestMethod]
        public void TestUEntryClasses_HaveTheFieldsOfTheTableAndNoOthers()
        {
            foreach ((XahauLedgerEntryType type, Type model) in LedgerEntryModels.All)
            {
                string name = type.ToString();
                List<string> expected = Table.CommonFields.Concat(Table.ByName[name].Fields)
                    .Select(field => field.Name)
                    .Append("index")
                    .Concat(AddedByRpc.GetValueOrDefault(name) ?? Array.Empty<string>())
                    .ToList();

                CollectionAssert.AreEquivalent(expected, Members(model).Select(member => member.Name).ToList(), name);
            }
        }

        [TestMethod]
        public void TestUEntryClasses_HaveMembersThatFitTheDefinitions()
        {
            Dictionary<string, string> types = JsonNode.Parse(XahauProtocol.DefinitionsJson)!["FIELDS"]!.AsArray()
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());
            HashSet<string> added = AddedByRpc.Values.SelectMany(names => names).Append("index").ToHashSet();
            NullabilityInfoContext nullability = new();
            Queue<Type> pending = new(LedgerEntryModels.All.Values);
            HashSet<Type> seen = new();

            while (pending.TryDequeue(out Type? model))
            {
                if (!seen.Add(model))
                    continue;
                foreach (JsonPropertyInfo member in Members(model))
                {
                    string place = $"{model.Name}.{member.Name}";
                    PropertyInfo property = (PropertyInfo)member.AttributeProvider!;
                    // Metadata has parts of objects, so nothing can be required or filled in.
                    Assert.IsFalse(member.IsRequired, place);
                    Assert.AreEqual(NullabilityState.Nullable, nullability.Create(property).ReadState, place);
                    if (added.Contains(member.Name) || member.Name == "LedgerEntryType")
                        continue;
                    Assert.IsTrue(
                        string.Equals(member.Name.Replace("ID", "Id"), property.Name, StringComparison.OrdinalIgnoreCase), place);

                    Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                    Type? element = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                        ? type.GetGenericArguments()[0]
                        : null;
                    bool fits = types[member.Name] switch
                    {
                        "UInt8" => type == typeof(byte),
                        "UInt16" => type == typeof(ushort),
                        "UInt32" => type == typeof(uint),
                        "UInt64" => type == typeof(ulong) && member.CustomConverter is not null,
                        "Hash128" or "Hash160" or "Hash256" or "Blob" or "AccountID" or "Currency" => type == typeof(string),
                        "Amount" => type == typeof(XahauAmount),
                        "Vector256" => element == typeof(string),
                        "STArray" => element is { IsClass: true } || type == typeof(XahauRawJson),
                        "STObject" => type.IsClass && type != typeof(string),
                        _ => false,
                    };
                    Assert.IsTrue(fits, $"{place} is {types[member.Name]} but {type.Name}");

                    Type inner = element ?? type;
                    if (inner.Namespace?.StartsWith("Xahau.Models", StringComparison.Ordinal) == true
                        && inner != typeof(XahauAmount) && inner != typeof(XahauTransactionResponse))
                    {
                        pending.Enqueue(inner);
                    }
                }
            }
        }

        [TestMethod]
        public void TestUEntryClasses_NameTheFlagsOfTheTable()
        {
            foreach ((XahauLedgerEntryType type, Type model) in LedgerEntryModels.All)
            {
                IReadOnlyDictionary<string, uint> flags = Table.ByName[type.ToString()].Flags;
                PropertyInfo? named = model.GetProperty("EntryFlags");
                Assert.AreEqual(flags.Count > 0, named is not null, type.ToString());
                if (named is not null)
                    AssertFlags(flags, Nullable.GetUnderlyingType(named.PropertyType)!);
            }
            AssertFlags(Table.RemarkFlags, typeof(RemarkFlags));
        }

        private static void AssertFlags(IReadOnlyDictionary<string, uint> expected, Type enumeration)
        {
            Assert.IsNotNull(enumeration.GetCustomAttribute<FlagsAttribute>(), enumeration.Name);
            CollectionAssert.AreEquivalent(
                expected.Select(flag => $"{flag.Key["lsf".Length..].ToUpperInvariant()}={flag.Value}").ToList(),
                Enum.GetNames(enumeration)
                    .Where(name => name != "None")
                    .Select(name => $"{name.ToUpperInvariant()}={Convert.ToUInt32(Enum.Parse(enumeration, name))}")
                    .ToList(),
                enumeration.Name);
        }

        [TestMethod]
        public void TestUEntryVectors_ReadInStrictModeIntoTheirClassAndWriteBack()
        {
            Assert.AreEqual(182, Entries.Value.Count);
            foreach ((string type, string index, _, string json) in Entries.Value)
            {
                string what = $"{type} {index}";
                List<string> unknownMembers = new();
                XahauLedgerEntry entry = JsonSerializer.Deserialize<XahauLedgerEntry>(
                    json, XahauJsonOptions.CreateStrict(unknownMembers))!;

                Assert.AreEqual(LedgerEntryModels.All[Enum.Parse<XahauLedgerEntryType>(type)], entry.GetType(), what);
                Assert.AreEqual(index, entry.Id, what);
                AssertOnlyMissingTransactionClasses(unknownMembers, what);
                NetworkVectors.AssertSameFields(json, Write(entry), what);
            }
        }

        [TestMethod]
        public void TestUEntryVectors_ReadFromTheirBytes()
        {
            foreach ((string type, string index, string blob, string json) in Entries.Value)
            {
                string what = $"{type} {index}";
                XahauLedgerEntry entry = XahauBinary.ReadLedgerEntry(blob, index);

                Assert.AreEqual(LedgerEntryModels.All[Enum.Parse<XahauLedgerEntryType>(type)], entry.GetType(), what);
                NetworkVectors.AssertSameFields(json, Write(entry), what);
            }
        }

        [TestMethod]
        public void TestUMetadataVectors_GiveTheTypedFieldsOfEveryNode()
        {
            int parts = 0;
            foreach (NetworkVector vector in NetworkVectors.Metadata)
            {
                List<string> unknownMembers = new();
                XahauTransactionMetadata metadata = JsonSerializer.Deserialize<XahauTransactionMetadata>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;
                AssertOnlyMissingTransactionClasses(unknownMembers, vector.ToString());

                foreach (AffectedNode node in metadata.AffectedNodes!)
                {
                    foreach (LedgerEntryFields? fields in new[] { node.NewFields, node.FinalFields, node.PreviousFields })
                    {
                        if (fields is null)
                            continue;
                        parts++;
                        string what = $"{vector} {node.LedgerEntryTypeName} {node.LedgerIndex}";
                        XahauLedgerEntry entry = fields.Entry;

                        Assert.AreEqual(node.LedgerEntryTypeName, entry.Type.ToString(), what);
                        Assert.AreEqual(node.LedgerIndex, entry.Id, what);
                        Assert.IsNotInstanceOfType<XahauLedgerEntryUnknown>(entry, what);
                        JsonObject written = JsonNode.Parse(Write(entry))!.AsObject();
                        written.Remove("LedgerEntryType");
                        written.Remove("index");
                        NetworkVectors.AssertSameFields(fields.ToString(), written.ToJsonString(), what);
                    }
                }
            }
            Assert.IsTrue(parts > 2000, $"Only {parts} parts.");
        }

        /// <summary>The classes of transactions come with their own task; an emitted one can be of any type.</summary>
        private static void AssertOnlyMissingTransactionClasses(IEnumerable<string> unknownMembers, string what)
        {
            foreach (string member in unknownMembers)
            {
                int at = member.IndexOf("TransactionType=", StringComparison.Ordinal);
                Assert.IsTrue(
                    at >= 0 && !TransactionModels.All.ContainsKey(
                        Enum.Parse<XahauTransactionType>(member[(at + "TransactionType=".Length)..])),
                    $"{what}: {member}");
            }
        }

        /// <summary>The types the network vectors have nothing of. Made up, and taken through the bytes as well.</summary>
        [TestMethod]
        [DataRow("""{"LedgerEntryType":"AppLoader","Flags":0,"Owner":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","AppLoader":"3C68746D6C3E","AppLoaderSequence":7,"PreviousTxnID":"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A","PreviousTxnLgrSeq":5}""")]
        [DataRow("""{"LedgerEntryType":"ImportVLSequence","Flags":0,"PublicKey":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734","ImportSequence":84}""")]
        [DataRow("""{"LedgerEntryType":"LedgerHashes","Flags":0,"FirstLedgerSequence":2,"LastLedgerSequence":256,"Hashes":["16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A"]}""")]
        [DataRow("""{"LedgerEntryType":"Manifest","Flags":0,"Account":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","PublicKey":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734","SigningPubKey":"02393FD407674EF57E4C6D6F0E1FEB4AA08A502F83E95B5B6007E83892FCCE1F31","Sequence":3,"Version":1,"Domain":"782E6F7267","MasterSignature":"AB","Signature":"CD","ManifestID":"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A","OwnerNode":"0","PreviousTxnID":"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A","PreviousTxnLgrSeq":5}""")]
        [DataRow("""{"LedgerEntryType":"NegativeUNL","Flags":0,"DisabledValidators":[{"DisabledValidator":{"PublicKey":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734","FirstLedgerSequence":256}}],"ValidatorToDisable":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734","ValidatorToReEnable":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734"}""")]
        [DataRow("""{"LedgerEntryType":"PayChannel","Flags":0,"Account":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","Destination":"rrhnuwugM9DjMLrfMtmpHeVet1RF4teruE","Amount":"1000","Balance":"1","PublicKey":"ED2677ABFFD1B33AC6FBC3062B71F1E8397C1505E1C42C64D11AD1B28FF73F4734","SettleDelay":60,"TransferRate":1000000000,"Expiration":10,"CancelAfter":20,"SourceTag":1,"DestinationTag":2,"OwnerNode":"1a","DestinationNode":"0","PreviousTxnID":"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A","PreviousTxnLgrSeq":5}""")]
        public void TestUMadeUpEntries_ReadAndWriteBackAndSurviveTheirBytes(string json)
        {
            List<string> unknownMembers = new();
            XahauLedgerEntry entry = JsonSerializer.Deserialize<XahauLedgerEntry>(
                json, XahauJsonOptions.CreateStrict(unknownMembers))!;
            string type = JsonNode.Parse(json)!["LedgerEntryType"]!.GetValue<string>();

            Assert.AreEqual(LedgerEntryModels.All[Enum.Parse<XahauLedgerEntryType>(type)], entry.GetType(), Write(entry));
            Assert.AreEqual(0, unknownMembers.Count, string.Join(", ", unknownMembers));
            NetworkVectors.AssertSameFields(json, Write(entry), type);
            string blob = XahauBinary.Encode(JsonNode.Parse(Write(entry))!.AsObject());
            NetworkVectors.AssertSameFields(json, Write(XahauBinary.ReadLedgerEntry(blob)), type);
        }

        [TestMethod]
        public void TestUEntry_OfATypeWithoutAClassKeepsItsJson()
        {
            const string json =
                """{"LedgerEntryType":"NFTokenPage","Flags":0,"NFTokens":[],"index":"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A"}""";

            XahauLedgerEntryUnknown entry = (XahauLedgerEntryUnknown)Entry(json);

            Assert.AreEqual(XahauLedgerEntryType.NFTokenPage, entry.Type);
            Assert.IsNull(entry.DecodeError);
            Assert.AreEqual("16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A", entry.Id);
            NetworkVectors.AssertSameFields(json, Write(entry), "NFTokenPage");
        }

        [TestMethod]
        public void TestUPage_KeepsItsOtherObjectsWhenOneCannotBeRead()
        {
            const string page =
                """[{"LedgerEntryType":"Ticket","TicketSequence":"five","Flags":0},{"LedgerEntryType":"Ticket","TicketSequence":5},{"LedgerEntryType":"SomethingNew","Flags":3},{"Flags":1},7,"16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A",null]""";

            List<XahauLedgerEntry?> entries = NetworkVectors.Read<List<XahauLedgerEntry?>>(page);

            XahauLedgerEntryUnknown broken = (XahauLedgerEntryUnknown)entries[0]!;
            Assert.IsNotNull(broken.DecodeError);
            Assert.AreEqual(0u, broken.Flags);
            Assert.AreEqual(5u, ((TicketEntry)entries[1]!).TicketSequence);
            Assert.AreEqual(XahauLedgerEntryType.Unknown, entries[2]!.Type);
            Assert.AreEqual("SomethingNew", entries[2]!.LedgerEntryTypeName);
            Assert.IsNull(((XahauLedgerEntryUnknown)entries[2]!).DecodeError);
            Assert.IsNotNull(((XahauLedgerEntryUnknown)entries[3]!).DecodeError);
            Assert.IsNotNull(((XahauLedgerEntryUnknown)entries[4]!).DecodeError);
            Assert.AreEqual("16D683DA89D3C6D6FC7465ECECD77BCC0980AA40786DBF8FF4586455FFB4FE7A", entries[5]!.Id);
            Assert.IsNull(entries[6]);
        }

        [TestMethod]
        public void TestUStrict_ReportsWhatTheClassOfANodeDoesNotHave()
        {
            const string json =
                """{"AffectedNodes":[{"ModifiedNode":{"LedgerEntryType":"Ticket","LedgerIndex":"AB","FinalFields":{"TicketSequence":1,"Brand":2},"PreviousFields":{"TicketSequence":"x"}}},{"DeletedNode":{"LedgerEntryType":"DID","FinalFields":{"Data":"00"}}}]}""";
            List<string> unknownMembers = new();

            JsonSerializer.Deserialize<XahauTransactionMetadata>(json, XahauJsonOptions.CreateStrict(unknownMembers));

            Assert.AreEqual(3, unknownMembers.Count, string.Join(", ", unknownMembers));
            Assert.AreEqual("AffectedNodes[0].ModifiedNode.FinalFields.Brand", unknownMembers[0]);
            StringAssert.StartsWith(unknownMembers[1], "AffectedNodes[0].ModifiedNode.PreviousFields: ");
            Assert.AreEqual("AffectedNodes[1].DeletedNode.FinalFields.LedgerEntryType=DID", unknownMembers[2]);
        }

        [TestMethod]
        public void TestUPreviousFields_HaveOnlyWhatChanged()
        {
            const string json =
                """{"AffectedNodes":[{"ModifiedNode":{"LedgerEntryType":"AccountRoot","LedgerIndex":"AB","PreviousFields":{"Balance":"5"}}}]}""";

            AffectedNode node = NetworkVectors.Read<XahauTransactionMetadata>(json).AffectedNodes![0];
            AccountRootEntry previous = (AccountRootEntry)node.PreviousFields!.Entry;

            Assert.AreEqual(XahauAmount.Native(5), previous.Balance);
            Assert.IsNull(previous.Sequence);
            Assert.IsNull(previous.Flags);
            Assert.IsNull(previous.EntryFlags);
            Assert.AreSame(previous, node.PreviousFields.Entry);
        }

        [TestMethod]
        public void TestUAccount_KeepsWhatAccountInfoAdds()
        {
            const string json =
                """{"LedgerEntryType":"AccountRoot","Flags":2147745793,"urlgravatar":"http://www.gravatar.com/avatar/00","signer_lists":[{"LedgerEntryType":"SignerList","SignerQuorum":1}]}""";

            AccountRootEntry account = (AccountRootEntry)Entry(json);

            Assert.AreEqual("http://www.gravatar.com/avatar/00", account.UrlGravatar);
            Assert.AreEqual(1u, account.SignerLists![0].SignerQuorum);
            // A bit that this library does not know stays in the number and the value of the enum.
            Assert.AreEqual(2147745793u, account.Flags);
            Assert.IsTrue(account.EntryFlags!.Value.HasFlag(AccountRootFlags.DisallowIncomingRemit));
            Assert.AreEqual(2147745793u, (uint)account.EntryFlags.Value);
            NetworkVectors.AssertSameFields(json, Write(account), "account_info");
        }

        [TestMethod]
        [DataRow("data", "index")]
        [DataRow("tx_blob", "hash")]
        [DataRow("node_binary", "index")]
        public void TestUBinaryForms_OfTheNodeAreRead(string holder, string idName)
        {
            (string type, string index, string blob, string json) = Entries.Value.First(line => line.Type == "Ticket");
            string form = new JsonObject { [holder] = blob, [idName] = index }.ToJsonString();

            XahauLedgerEntry entry = Entry(form);

            Assert.IsInstanceOfType<TicketEntry>(entry, type);
            NetworkVectors.AssertSameFields(json, Write(entry), type);
        }

        [TestMethod]
        public void TestUBytes_ThatAreCutAreAnUnknownObject()
        {
            string blob = Entries.Value.First(line => line.Type == "Ticket").Blob;

            XahauLedgerEntryUnknown entry = (XahauLedgerEntryUnknown)XahauBinary.ReadLedgerEntry(blob[..^2], "AB");

            Assert.IsNotNull(entry.DecodeError);
            Assert.AreEqual(blob[..^2], entry.Blob);
            Assert.AreEqual(blob[..^2], ((XahauLedgerEntryUnknown)Entry(Write(entry))).Blob);
        }

        /// <summary>A position is empty only when nothing at all is said about it.</summary>
        [TestMethod]
        [DataRow("{}", true)]
        [DataRow("""{"HookOn":"00"}""", false)]
        [DataRow("""{"HookNamespace":"00"}""", false)]
        [DataRow("""{"Flags":1}""", false)]
        [DataRow("""{"HookParameters":[]}""", false)]
        public void TestUHookPosition_IsEmptyOnlyWithoutAnyMember(string json, bool empty)
            => Assert.AreEqual(empty, NetworkVectors.Read<InstalledHook>(json).IsEmpty);

        [TestMethod]
        public void TestUHook_HasEmptyPositions()
        {
            List<InstalledHook> positions = Entries.Value
                .Where(line => line.Type == "Hook")
                .SelectMany(line => ((HookEntry)Entry(line.Json)).Hooks!)
                .ToList();

            Assert.IsTrue(positions.Any(hook => hook.IsEmpty));
            Assert.IsTrue(positions.Any(hook => !hook.IsEmpty));
        }
    }
}
