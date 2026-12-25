using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;
using Xrpl.BinaryCodec.Util;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// The protocol tables of one network: the native currency, the fields, the transaction types, the ledger entry
    /// types and the result codes.
    /// </summary>
    /// <remarks>
    /// <see cref="Xrpl"/> wraps the process-wide tables of this library (<see cref="Field.Values"/> and the others) and
    /// is therefore as changeable as their entries are. It keeps the table instances it saw when it was first used:
    /// replacing a public <c>Values</c> member afterwards, such as <see cref="TransactionType.Values"/>, does not
    /// change this set.
    /// A set made by <see cref="Parse"/> does not change and shares no field, type or code object with those tables.
    /// It does share the <see cref="FieldType"/> objects, which it only reads.
    /// </remarks>
    public sealed class ProtocolDefinitions
    {
        /// <summary>
        /// Code of the XRP Ledger's native currency, for the static members of <see cref="Currency"/>: they are
        /// initialized while the XRP Ledger set is being built and cannot ask it.
        /// </summary>
        internal const string XrplNativeCurrencyCode = "XRP";

        private static readonly Lazy<ProtocolDefinitions> XrplDefinitions =
            new Lazy<ProtocolDefinitions>(CreateXrpl, LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly ProtocolRules _rules;
        private readonly Table<Field> _fields;
        private readonly Table<TransactionType> _transactionTypes;
        private readonly Table<LedgerEntryType> _ledgerEntryTypes;
        private readonly Table<EngineResult> _transactionResults;

        private readonly Currency _sharedNative;
        private readonly Field _flags;
        private readonly Field _hash;
        private readonly Field _index;

        // Filled as fields are met, because the static tables can still grow after the XRP Ledger set is made. A race
        // writes the same codec twice. Fields are equal only when they are the same object.
        private readonly ConcurrentDictionary<Field, FieldCodec> _codecs = new ConcurrentDictionary<Field, FieldCodec>();

        private ProtocolDefinitions(
            ProtocolRules rules,
            Table<Field> fields,
            Table<TransactionType> transactionTypes,
            Table<LedgerEntryType> ledgerEntryTypes,
            Table<EngineResult> transactionResults,
            Currency sharedNative,
            Field flags,
            Field hash,
            Field index)
        {
            _sharedNative = sharedNative;
            _flags = flags;
            _hash = hash;
            _index = index;
            Permissions = rules.NamedPermissions ? new PermissionNames(transactionTypes.Items) : null;
            _rules = rules;
            _fields = fields;
            _transactionTypes = transactionTypes;
            _ledgerEntryTypes = ledgerEntryTypes;
            _transactionResults = transactionResults;
        }

        /// <summary>The XRP Ledger tables built into this library. The objects are the public static ones, such as <see cref="Field.Flags"/>.</summary>
        /// <remarks>
        /// The first object, parser or value the codec makes for the XRP Ledger already uses this set. To take effect, a
        /// replacement of a public <c>Values</c> member such as <see cref="EngineResult.Values"/> has to come before that.
        /// </remarks>
        public static ProtocolDefinitions Xrpl
        {
            [XrplFacade]
            get => XrplDefinitions.Value;
        }

        /// <summary>Code of the native currency.</summary>
        public string NativeCurrencyCode => _rules.NativeCurrencyCode;

        /// <summary>Finds a field by its name. Every <c>TryGet</c> method answers <c>false</c> for a <c>null</c> name.</summary>
        public bool TryGetField(string name, out Field field) => _fields.TryGet(name, out field);

        /// <summary>
        /// Finds a field by its code, <c>(type code &lt;&lt; 16) | field number</c>.
        /// </summary>
        /// <remarks>A parsed set does not list the entries that never appear in a binary by code.</remarks>
        public bool TryGetField(int code, out Field field) => _fields.TryGet(code, out field);

        /// <summary>Finds the code of a transaction type.</summary>
        public bool TryGetTransactionType(string name, out int code) => _transactionTypes.TryGetCode(name, out code);

        /// <summary>Finds the name of a transaction type.</summary>
        public bool TryGetTransactionType(int code, out string name) => _transactionTypes.TryGetName(code, out name);

        /// <summary>Finds the code of a ledger entry type.</summary>
        public bool TryGetLedgerEntryType(string name, out int code) => _ledgerEntryTypes.TryGetCode(name, out code);

        /// <summary>Finds the name of a ledger entry type.</summary>
        public bool TryGetLedgerEntryType(int code, out string name) => _ledgerEntryTypes.TryGetName(code, out name);

        /// <summary>Finds the code of a transaction result.</summary>
        public bool TryGetTransactionResult(string name, out int code) => _transactionResults.TryGetCode(name, out code);

        /// <summary>Finds the name of a transaction result.</summary>
        public bool TryGetTransactionResult(int code, out string name) => _transactionResults.TryGetName(code, out name);

        internal bool IsDecimalUInt64(Field field)
            => field.Type == FieldType.Uint64 && _rules.DecimalUInt64Fields.Contains(field.Name);

        internal bool NamedPermissions => _rules.NamedPermissions;

        /// <summary>The names of permissions, or <c>null</c> when <c>PermissionValue</c> is a plain number.</summary>
        internal PermissionNames Permissions { get; }

        /// <summary>
        /// The native currency: twenty zero bytes that are written as <see cref="NativeCurrencyCode"/>. The XRP Ledger's
        /// is always <see cref="Currency.Xrp"/>. A parsed set makes a new one each time, because its bytes can be changed.
        /// </summary>
        internal Currency Native => _sharedNative ?? new Currency(new byte[20], NativeCurrencyCode);

        /// <summary>
        /// Whether this is <see cref="Xrpl"/>. The codec keeps some behavior for it that a node does not have, because
        /// callers may depend on that. A parsed set has no such callers and refuses these values:
        /// <list type="bullet">
        /// <item><description>an amount in the native currency given as an object without an issuer;</description></item>
        /// <item><description>a native amount or issue that names the zero account as its issuer, and an issued one that
        /// names no issuer;</description></item>
        /// <item><description>an amount whose <see cref="Amount.Value"/> was replaced by one of another kind, or an issued
        /// one whose issuer was made the zero account by changing its bytes;</description></item>
        /// <item><description>a currency whose bytes were changed.</description></item>
        /// </list>
        /// The other way round, this set refuses an empty string in a <c>Currency</c> field, where a parsed set reads the
        /// native currency, as a node does; in a path step both refuse it.
        /// </summary>
        internal bool IsBuiltIn => _sharedNative != null;

        // The fields this library itself needs. They are held and not looked up, because a caller can register another
        // field under one of these names.
        internal Field FlagsField => _flags ?? throw NoField("Flags");

        internal Field HashField => _hash ?? throw NoField("hash");

        internal Field IndexField => _index ?? throw NoField("index");

        private static KeyNotFoundException NoField(string name)
            => new KeyNotFoundException($"The definitions have no field '{name}'.");

        /// <summary>
        /// The field of this set that has the name and the code of <paramref name="field"/>, which can come from
        /// another set.
        /// </summary>
        /// <exception cref="ProtocolMismatchException">This set has no such field.</exception>
        internal Field Own(Field field) => Own(_fields, field, "field");

        /// <inheritdoc cref="Own(Field)"/>
        internal TransactionType Own(TransactionType type) => Own(_transactionTypes, type, "transaction type");

        /// <inheritdoc cref="Own(Field)"/>
        internal LedgerEntryType Own(LedgerEntryType type) => Own(_ledgerEntryTypes, type, "ledger entry type");

        /// <inheritdoc cref="Own(Field)"/>
        internal EngineResult Own(EngineResult result) => Own(_transactionResults, result, "transaction result");

        private T Own<T>(Table<T> table, T item, string what) where T : EnumItem
        {
            if (table.TryOwn(item, out T own))
                return own;

            string here = table.TryGetName(item.Ordinal, out string other)
                ? $"where this code is '{other}'"
                : "which have no such code";
            throw new ProtocolMismatchException(
                $"The {what} '{item.Name}' (code {item.Ordinal}) is not part of the {NativeCurrencyCode} definitions, {here}.");
        }

        /// <summary>Reads the value of one of this set's fields. The parser has to carry this set.</summary>
        internal ISerializedType ReadValue(Field field, BinaryParser parser, int? hint)
        {
            FromParser custom = field.CustomFromParser;
            return custom != null ? custom(parser, hint) : CodecOf(field).FromParser(parser, hint);
        }

        /// <summary>Builds the value of one of this set's fields from JSON.</summary>
        internal ISerializedType ValueFromJson(Field field, JsonNode token, bool strict)
        {
            FromJson custom = field.CustomFromJson;
            return custom != null ? custom(token) : CodecOf(field).FromJson(token, this, strict);
        }

        /// <exception cref="InvalidOperationException">No value can have the type of the field.</exception>
        internal FieldCodec CodecOf(Field field)
        {
            if (_codecs.TryGetValue(field, out FieldCodec codec))
                return codec;

            codec = FieldCodecs.Bind(field, this);
            _codecs[field] = codec;
            return codec;
        }

        internal TransactionType TransactionTypeFromJson(JsonNode token) => _transactionTypes.FromJson(token, "transaction type");

        internal LedgerEntryType LedgerEntryTypeFromJson(JsonNode token) => _ledgerEntryTypes.FromJson(token, "ledger entry type");

        internal EngineResult TransactionResultFromJson(JsonNode token) => _transactionResults.FromJson(token, "transaction result");

        internal TransactionType ReadTransactionType(BinaryParser parser)
            => _transactionTypes.Get(Bits.ToUInt16(parser.Read(2), 0), "transaction type");

        internal LedgerEntryType ReadLedgerEntryType(BinaryParser parser)
            => _ledgerEntryTypes.Get(Bits.ToUInt16(parser.Read(2), 0), "ledger entry type");

        internal EngineResult ReadTransactionResult(BinaryParser parser)
            => _transactionResults.Get(parser.Read(1)[0], "transaction result");

        /// <summary>
        /// Builds a set from a definitions file in the form of a node's <c>server_definitions</c>: the sections
        /// <c>TYPES</c>, <c>FIELDS</c>, <c>LEDGER_ENTRY_TYPES</c>, <c>TRANSACTION_TYPES</c> and
        /// <c>TRANSACTION_RESULTS</c>. Other members are ignored, except <c>native_currency_code</c>, which has to
        /// agree with <paramref name="rules"/> when present.
        /// </summary>
        /// <remarks>
        /// The end-of-object and end-of-array fields are always serialized, whatever the file says about them. The
        /// service entries (<c>Generic</c>, <c>hash</c>, <c>Transaction</c> and the like) can be found by name and
        /// cannot be written.
        /// </remarks>
        /// <exception cref="ArgumentNullException">An argument is <c>null</c>.</exception>
        /// <exception cref="ProtocolDefinitionsException">
        /// The file is not readable; a section or a property is missing, or a section or a name is empty; the type of
        /// a field is unknown or absent from <c>TYPES</c>; a name or a code is repeated or out of range; an ordinary
        /// field is marked as not serialized; a decimal field of the rules is not a UInt64 field of the file; or the
        /// native currency code differs from the rules.
        /// </exception>
        public static ProtocolDefinitions Parse(string json, ProtocolRules rules)
        {
            if (json == null)
                throw new ArgumentNullException(nameof(json));
            if (rules == null)
                throw new ArgumentNullException(nameof(rules));

            return DefinitionsParser.Parse(json, rules);
        }

        private static ProtocolDefinitions CreateXrpl()
        {
            // The tables have to be complete before anything is looked up in them. Running the initializers here, in
            // the order of their dependencies, keeps that true whichever member of the library was touched first.
            RuntimeHelpers.RunClassConstructor(typeof(FieldType).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(Field).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(TransactionType).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(LedgerEntryType).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(EngineResult).TypeHandle);

            return new ProtocolDefinitions(
                new ProtocolRules(XrplNativeCurrencyCode, StObject.BaseTenUint64Fields, namedPermissions: true),
                new Table<Field>(Field.Values),
                new Table<TransactionType>(TransactionType.Values),
                new Table<LedgerEntryType>(LedgerEntryType.Values),
                new Table<EngineResult>(EngineResult.Values),
                Currency.Xrp,
                Field.Flags,
                Field.hash,
                Field.index);
        }

        /// <summary>One table by name and by code, over either a live static enumeration or private dictionaries.</summary>
        private sealed class Table<T> where T : EnumItem
        {
            private readonly Enumeration<T> _static;
            private readonly Dictionary<string, T> _byName;
            private readonly Dictionary<int, T> _byCode;

            public Table(Enumeration<T> values)
            {
                _static = values;
            }

            public Table()
            {
                _byName = new Dictionary<string, T>(StringComparer.Ordinal);
                _byCode = new Dictionary<int, T>();
            }

            public void Add(T item, bool listByCode = true)
            {
                if (_byName.ContainsKey(item.Name))
                    throw new ProtocolDefinitionsException($"'{item.Name}' is defined twice.");
                if (listByCode)
                {
                    if (_byCode.TryGetValue(item.Ordinal, out T other))
                        throw new ProtocolDefinitionsException($"'{item.Name}' repeats the code {item.Ordinal} of '{other.Name}'.");
                    _byCode.Add(item.Ordinal, item);
                }
                _byName.Add(item.Name, item);
            }

            public bool TryGet(string name, out T item)
            {
                if (name == null)
                {
                    item = null;
                    return false;
                }
                return _static != null ? _static.TryGet(name, out item) : _byName.TryGetValue(name, out item);
            }

            public bool TryGet(int code, out T item)
                => _static != null ? _static.TryGet(code, out item) : _byCode.TryGetValue(code, out item);

            /// <summary>Every entry, read again on each enumeration.</summary>
            public IEnumerable<T> Items => _static != null ? (IEnumerable<T>)_static : _byName.Values;

            /// <summary>Finds the entry with both the name and the code of <paramref name="item"/>.</summary>
            public bool TryOwn(T item, out T own)
            {
                // Everything that was not parsed is an XRP Ledger entry, registered in the static tables or not.
                if (_static != null && !item.IsParsed)
                {
                    own = item;
                    return true;
                }

                if (TryGet(item.Ordinal, out own) && ReferenceEquals(own, item))
                    return true;
                return TryGet(item.Name, out own) && own.Ordinal == item.Ordinal;
            }

            /// <exception cref="KeyNotFoundException">No entry has this code.</exception>
            public T Get(int code, string what)
                => TryGet(code, out T item)
                    ? item
                    : throw new KeyNotFoundException($"The code {code} is not a {what} of these definitions.");

            /// <summary>Finds the entry that a JSON string names or a JSON number numbers.</summary>
            /// <exception cref="KeyNotFoundException">There is no such entry.</exception>
            public T FromJson(JsonNode token, string what)
            {
                if (token.GetValueKind() != JsonValueKind.String)
                    return Get(token.GetValue<int>(), what);

                string name = token.GetValue<string>();
                return TryGet(name, out T item)
                    ? item
                    : throw new KeyNotFoundException($"'{name}' is not a {what} of these definitions.");
            }

            public bool TryGetCode(string name, out int code)
            {
                bool found = TryGet(name, out T item);
                code = found ? item.Ordinal : 0;
                return found;
            }

            public bool TryGetName(int code, out string name)
            {
                bool found = TryGet(code, out T item);
                name = found ? item.Name : null;
                return found;
            }
        }

        private static class DefinitionsParser
        {
            private const string ObjectEndMarker = "ObjectEndMarker";
            private const string ArrayEndMarker = "ArrayEndMarker";

            /// <summary>Type names as definitions files spell them.</summary>
            private static readonly Dictionary<string, FieldType> FieldTypes = new Dictionary<string, FieldType>(StringComparer.Ordinal)
            {
                ["Unknown"] = FieldType.Unknown,
                ["Done"] = FieldType.Done,
                ["NotPresent"] = FieldType.NotPresent,
                ["UInt16"] = FieldType.Uint16,
                ["UInt32"] = FieldType.Uint32,
                ["UInt64"] = FieldType.Uint64,
                ["Hash128"] = FieldType.Hash128,
                ["Hash256"] = FieldType.Hash256,
                ["Amount"] = FieldType.Amount,
                ["Blob"] = FieldType.Blob,
                ["AccountID"] = FieldType.AccountId,
                ["Number"] = FieldType.Number,
                ["Int32"] = FieldType.Int32,
                ["Int64"] = FieldType.Int64,
                ["STObject"] = FieldType.StObject,
                ["STArray"] = FieldType.StArray,
                ["UInt8"] = FieldType.Uint8,
                ["Hash160"] = FieldType.Hash160,
                ["PathSet"] = FieldType.PathSet,
                ["Vector256"] = FieldType.Vector256,
                ["UInt96"] = FieldType.UInt96,
                ["Hash192"] = FieldType.Hash192,
                ["Hash384"] = FieldType.Hash384,
                ["Hash512"] = FieldType.Hash512,
                ["Issue"] = FieldType.Issue,
                ["XChainBridge"] = FieldType.XChainBridge,
                ["Currency"] = FieldType.Currency,
                ["Transaction"] = FieldType.Transaction,
                ["LedgerEntry"] = FieldType.LedgerEntry,
                ["Validation"] = FieldType.Validation,
                ["Metadata"] = FieldType.Metadata,
            };

            /// <summary>Entries a definitions file lists and no binary contains.</summary>
            private static readonly HashSet<string> ServiceFields = new HashSet<string>(StringComparer.Ordinal)
            {
                "Generic", "Invalid", "hash", "index", "taker_gets_funded", "taker_pays_funded",
                "Transaction", "LedgerEntry", "Validation", "Metadata",
            };

            public static ProtocolDefinitions Parse(string json, ProtocolRules rules)
            {
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(json);
                }
                catch (JsonException e)
                {
                    throw new ProtocolDefinitionsException($"The definitions are not valid JSON: {e.Message}", e);
                }

                using (document)
                {
                    Dictionary<string, JsonElement> sections = Members(document.RootElement, "The definitions");
                    CheckNativeCurrency(sections, rules);
                    HashSet<string> listedTypes = ReadTypes(Section(sections, "TYPES"));
                    Table<Field> fields = ReadFields(Section(sections, "FIELDS"), listedTypes);
                    CheckDecimalFields(fields, rules);

                    return new ProtocolDefinitions(
                        rules,
                        fields,
                        ReadCodes(sections, "TRANSACTION_TYPES", -1, ushort.MaxValue, TransactionType.CreateUnregistered),
                        ReadCodes(sections, "LEDGER_ENTRY_TYPES", -1, ushort.MaxValue, LedgerEntryType.CreateUnregistered),
                        ReadCodes(sections, "TRANSACTION_RESULTS", short.MinValue, byte.MaxValue, EngineResult.CreateUnregistered),
                        sharedNative: null,
                        flags: Find(fields, "Flags"),
                        hash: Find(fields, "hash"),
                        index: Find(fields, "index"));
                }
            }

            private static Field Find(Table<Field> fields, string name)
                => fields.TryGet(name, out Field field) ? field : null;

            private static Dictionary<string, JsonElement> Members(JsonElement element, string what)
            {
                if (element.ValueKind != JsonValueKind.Object)
                    throw new ProtocolDefinitionsException($"{what} is not a JSON object.");

                var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (members.ContainsKey(property.Name))
                        throw new ProtocolDefinitionsException($"{what} has '{property.Name}' twice.");
                    members.Add(property.Name, property.Value);
                }
                return members;
            }

            private static JsonElement Section(Dictionary<string, JsonElement> sections, string name)
                => sections.TryGetValue(name, out JsonElement section)
                    ? section
                    : throw new ProtocolDefinitionsException($"The section '{name}' is missing.");

            private static void CheckNativeCurrency(Dictionary<string, JsonElement> sections, ProtocolRules rules)
            {
                if (!sections.TryGetValue("native_currency_code", out JsonElement code))
                    return;

                if (code.ValueKind != JsonValueKind.String
                    || !string.Equals(code.GetString(), rules.NativeCurrencyCode, StringComparison.Ordinal))
                {
                    throw new ProtocolDefinitionsException(
                        $"native_currency_code is {code.GetRawText()} in the file and '{rules.NativeCurrencyCode}' in the rules.");
                }
            }

            private static int Integer(JsonElement element, string what)
                => element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value)
                    ? value
                    : throw new ProtocolDefinitionsException($"{what} is not an integer.");

            // The codec takes type codes from its own FieldType objects, so a file that numbers a type differently
            // describes a format this library cannot write.
            private static HashSet<string> ReadTypes(JsonElement types)
            {
                var listed = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, JsonElement> pair in Members(types, "TYPES"))
                {
                    CheckName(pair.Key, "TYPES");
                    int code = Integer(pair.Value, $"The type '{pair.Key}'");
                    if (FieldTypes.TryGetValue(pair.Key, out FieldType type) && type.Ordinal != code)
                        throw new ProtocolDefinitionsException($"The type '{pair.Key}' has the code {code}, expected {type.Ordinal}.");
                    listed.Add(pair.Key);
                }
                CheckNotEmpty(listed.Count, "TYPES");
                return listed;
            }

            private static void CheckName(string name, string section)
            {
                if (name.Length == 0)
                    throw new ProtocolDefinitionsException($"{section} has an entry with an empty name.");
            }

            private static void CheckNotEmpty(int count, string section)
            {
                if (count == 0)
                    throw new ProtocolDefinitionsException($"The section '{section}' is empty.");
            }

            // A misspelled name would otherwise leave the field hexadecimal without a word.
            private static void CheckDecimalFields(Table<Field> fields, ProtocolRules rules)
            {
                foreach (string name in rules.DecimalUInt64Fields)
                {
                    if (!fields.TryGet(name, out Field field) || field.Type != FieldType.Uint64)
                        throw new ProtocolDefinitionsException($"The rules name '{name}' as a decimal field, and the definitions have no UInt64 field of that name.");
                }
            }

            private static Table<T> ReadCodes<T>(
                Dictionary<string, JsonElement> sections,
                string section,
                int minimum,
                int maximum,
                Func<string, int, T> create) where T : EnumItem
            {
                var table = new Table<T>();
                JsonElement element = Section(sections, section);
                if (element.ValueKind != JsonValueKind.Object)
                    throw new ProtocolDefinitionsException($"{section} is not a JSON object.");

                // Repeated names are caught by the table, which reports them like repeated codes.
                int count = 0;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    CheckName(property.Name, section);
                    count++;
                    int code = Integer(property.Value, $"{section} '{property.Name}'");
                    if (code < minimum || code > maximum)
                        throw new ProtocolDefinitionsException($"{section} '{property.Name}' has the code {code}, out of range.");
                    table.Add(create(property.Name, code));
                }
                CheckNotEmpty(count, section);
                return table;
            }

            private static Table<Field> ReadFields(JsonElement fields, HashSet<string> listedTypes)
            {
                if (fields.ValueKind != JsonValueKind.Array)
                    throw new ProtocolDefinitionsException("FIELDS is not a JSON array.");
                CheckNotEmpty(fields.GetArrayLength(), "FIELDS");

                var table = new Table<Field>();
                var markers = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement entry in fields.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 2
                        || entry[0].ValueKind != JsonValueKind.String)
                    {
                        throw new ProtocolDefinitionsException($"A FIELDS entry is not a pair of name and properties: {entry.GetRawText()}");
                    }

                    string name = entry[0].GetString();
                    CheckName(name, "FIELDS");
                    Dictionary<string, JsonElement> properties = Members(entry[1], $"The field '{name}'");
                    Field field = ReadField(name, properties, listedTypes);
                    bool isMarker = name == ObjectEndMarker || name == ArrayEndMarker;
                    if (isMarker)
                        markers.Add(name);
                    table.Add(field, listByCode: !ServiceFields.Contains(name));
                }

                if (!markers.Contains(ObjectEndMarker))
                    table.Add(EndMarker(ObjectEndMarker, FieldType.StObject));
                if (!markers.Contains(ArrayEndMarker))
                    table.Add(EndMarker(ArrayEndMarker, FieldType.StArray));
                return table;
            }

            private static Field EndMarker(string name, FieldType type)
                => Field.CreateUnregistered(name, 1, type, isSigningField: true, isSerialised: true);

            private static Field ReadField(string name, Dictionary<string, JsonElement> properties, HashSet<string> listedTypes)
            {
                JsonElement Property(string property)
                    => properties.TryGetValue(property, out JsonElement value)
                        ? value
                        : throw new ProtocolDefinitionsException($"The field '{name}' has no '{property}'.");

                bool Flag(string property)
                {
                    JsonValueKind kind = Property(property).ValueKind;
                    if (kind != JsonValueKind.True && kind != JsonValueKind.False)
                        throw new ProtocolDefinitionsException($"'{property}' of the field '{name}' is not a boolean.");
                    return kind == JsonValueKind.True;
                }

                JsonElement typeName = Property("type");
                if (typeName.ValueKind != JsonValueKind.String || !FieldTypes.TryGetValue(typeName.GetString(), out FieldType type))
                    throw new ProtocolDefinitionsException($"The field '{name}' has the unknown type {typeName.GetRawText()}.");
                if (!listedTypes.Contains(typeName.GetString()))
                    throw new ProtocolDefinitionsException($"The type {typeName.GetRawText()} of the field '{name}' is not listed in TYPES.");

                int nth = Integer(Property("nth"), $"'nth' of the field '{name}'");
                bool isVlEncoded = Flag("isVLEncoded");
                bool isSerialised = Flag("isSerialized");
                bool isSigningField = Flag("isSigningField");

                if (name == ObjectEndMarker || name == ArrayEndMarker)
                {
                    FieldType expected = name == ObjectEndMarker ? FieldType.StObject : FieldType.StArray;
                    if (type != expected || nth != 1)
                        throw new ProtocolDefinitionsException($"The field '{name}' has to be number 1 of the type {expected.Name}.");
                    return EndMarker(name, expected);
                }

                if (ServiceFields.Contains(name))
                    return Field.CreateUnregistered(name, nth, type, isSigningField: false, isSerialised: false);

                // The serializer leaves such a field out without an error, so a wrong flag would sign a transaction
                // that lacks it.
                if (!isSerialised)
                    throw new ProtocolDefinitionsException($"The field '{name}' is marked as not serialized.");

                if (nth <= 0 || nth > byte.MaxValue || type.Ordinal <= 0 || type.Ordinal > byte.MaxValue)
                {
                    throw new ProtocolDefinitionsException(
                        $"The field '{name}' cannot be written: type {type.Name}, number {nth}.");
                }

                Field field = Field.CreateUnregistered(name, nth, type, isSigningField, isSerialised: true);
                if (field.IsVlEncoded != isVlEncoded)
                    throw new ProtocolDefinitionsException($"'isVLEncoded' of the field '{name}' contradicts its type {type.Name}.");
                return field;
            }
        }
    }
}
