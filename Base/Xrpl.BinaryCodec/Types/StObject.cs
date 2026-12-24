using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.BinaryCodec.Util;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/ripple-binary-codec/src/types/st-object.ts

namespace Xrpl.BinaryCodec.Types
{
    /// <summary>
    /// Class for Serializing/Deserializing objects
    /// </summary>
    public class StObject : ISerializedType
    {
        public SortedDictionary<Field, ISerializedType> Fields;
        /// <summary>
        /// Construct an empty STObject of the XRP Ledger
        /// </summary>
        [XrplFacade]
        public StObject() : this(ProtocolDefinitions.Xrpl)
        {
        }

        internal StObject(ProtocolDefinitions definitions)
        {
            Definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
            Fields = new SortedDictionary<Field, ISerializedType>(FieldKeyComparer.Instance);
        }

        /// <summary>The network whose fields and types this object has.</summary>
        internal ProtocolDefinitions Definitions { get; }

        /// <summary>
        /// Construct a STObject from a BinaryParser
        /// </summary>
        /// <param name="parser">BinaryParser to read STObject from</param>
        /// <param name="hint"></param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException">has field as null</exception>
        /// <exception cref="BinaryCodecException">
        /// For a network other than the XRP Ledger: the bytes are not exactly one object.
        /// </exception>
        public static StObject FromParser(BinaryParser parser, int? hint = null)
        {
            var so = new StObject(parser.Definitions);
            if (hint != null)
            {
                hint = parser.Pos() + hint;
            }
            bool ended = false;
            while (!parser.End(hint))
            {
                var field = parser.ReadField();
                if (field.Ordinal == BinarySerializer.ObjectEndMarkerCode)
                {
                    ended = true;
                    break;
                }
                if (parser.RequiresWholeObject)
                {
                    RequireNewField(parser, so, field);
                }
                var sizeHint = field.IsVlEncoded ? parser.ReadVlLength() : (int?)null;
                ISerializedType st;
                parser.EnterNested(field);
                try
                {
                    st = parser.Definitions.ReadValue(field, parser, sizeHint);
                }
                finally
                {
                    parser.ExitNested();
                }
                so.Fields[field] = st ?? throw new InvalidOperationException("Parsed " + field + " as null");
            }
            // An object inside another one has an end marker, and the outermost one has none.
            if (parser.RequiresWholeObject && ended == parser.IsOutermost)
            {
                throw new BinaryCodecException(ended
                    ? $"There is an end marker in {parser.Place()}, which has none."
                    : $"{parser.Place()} ends without its end marker.");
            }
            return so;
        }

        private static void RequireNewField(BinaryParser parser, StObject so, Field field)
        {
            if (field.Ordinal == BinarySerializer.ArrayEndMarkerCode)
            {
                throw new BinaryCodecException($"The end marker of an array is in {parser.Place()}, which is an object.");
            }
            if (so.Fields.ContainsKey(field))
            {
                throw new BinaryCodecException(parser.IsOutermost
                    ? $"{field.Name} is there twice."
                    : $"{parser.Place()}.{field.Name} is there twice.");
            }
        }

        /// <summary>
        /// Construct a STObject from a JSON object
        /// </summary>
        /// <param name="token">An object to include</param>
        /// <returns></returns>
        [XrplFacade]
        public static StObject FromJson(JsonNode token)
        {
            return FromJson(token, false);
        }
        /// <summary>
        /// Construct a STObject from a JSON object
        /// </summary>
        /// <param name="token">An object to include</param>
        /// <param name="signingOnly">include only the fields that take part in signing</param>
        /// <returns></returns>
        /// <exception cref="InvalidJsonException">unknown field or token is not an object</exception>
        [XrplFacade]
        public static StObject FromJson(JsonNode token, bool signingOnly)
        {
            StObject so = FromJson(token, ProtocolDefinitions.Xrpl, strict: signingOnly);
            return signingOnly ? so.FilterIsSigning() : so;
        }

        /// <summary>
        /// Builds an STObject from JSON, refusing members this codec does not know at any level,
        /// and keeping every field it does know.
        /// </summary>
        /// <remarks>
        /// For callers that need the strictness without the signing filter - computing an id over
        /// a transaction, where dropping the non-signing fields would hash something other than
        /// the transaction. <see cref="FromJson(JsonNode, bool)"/> ties the two together because
        /// one flag used to mean both.
        /// </remarks>
        [XrplFacade]
        public static StObject FromJsonStrict(JsonNode token)
        {
            return FromJson(token, ProtocolDefinitions.Xrpl, strict: true);
        }

        /// <summary>Builds an STObject of one network from JSON, keeping every field its definitions know.</summary>
        /// <param name="token">The object.</param>
        /// <param name="definitions">The network.</param>
        /// <param name="strict">
        /// Whether a member the definitions do not know is an error, at every level. Otherwise it is left out.
        /// </param>
        /// <exception cref="InvalidJsonException">
        /// A value cannot be read, or a member is unknown and <paramref name="strict"/> is set. The message then has
        /// the path of the member from <paramref name="token"/>.
        /// </exception>
        internal static StObject FromJson(JsonNode token, ProtocolDefinitions definitions, bool strict)
        {
            return ParseObject(token, definitions, strict, token);
        }

        /// <summary>
        /// Builds an STObject from JSON, rejecting members this codec does not know when
        /// <paramref name="strict"/> - at every level, not just this one.
        /// </summary>
        /// <remarks>
        /// The recursion is the point. Nested objects used to reach this class through a
        /// dispatch table whose delegate signature carried no flag, so
        /// they went through the lenient single-argument overload and an unknown member one level
        /// down was dropped without a word. A caller could be shown a transaction containing a
        /// member - a typo, or a field from an amendment newer than this SDK's definitions.json -
        /// sign it, and put it in the ledger without that member. The top level failed loudly; one
        /// level down it did not.
        /// <para>
        /// rippled does the opposite: <c>STParsedJSON::parseObject</c> recurses and answers
        /// <c>unknownField</c> at every level, so such a transaction does not parse at all.
        /// </para>
        /// <para>
        /// Strictness and the signing filter are separate concerns, and only look alike because
        /// one flag used to carry both. <c>FilterIsSigning</c> still applies to the top
        /// level alone - dropping non-signing fields out of nested objects would change what gets
        /// signed, which is not what this fixes.
        /// </para>
        /// </remarks>
        private static StObject ParseObject(JsonNode token, ProtocolDefinitions definitions, bool strict, JsonNode root)
        {
            if (!(token is JsonObject))
                throw new InvalidJsonException($"{token.GetValueKind()} is not an object");

            StObject so = new StObject(definitions);
            foreach (KeyValuePair<string, JsonNode?> pair in token.AsObject())
            {
                if (!definitions.TryGetField(pair.Key, out Field field))
                {
                    if (strict)
                        throw new InvalidJsonException($"unknown field {PathOf(token, root, pair.Key)}");
                    continue;
                }
                JsonNode value = pair.Value;
                ISerializedType st;
                try
                {
                    // Objects and arrays are walked here rather than through the table of codecs, so that an
                    // unknown member below them is reported with its path from the root.
                    st = field.Type == FieldType.StObject
                        ? ParseObject(value, definitions, strict, root)
                        : field.Type == FieldType.StArray
                            ? ParseArray(value, definitions, strict, root)
                            : definitions.ValueFromJson(field, value, strict);
                }
                catch (Exception e) when (e is InvalidOperationException || e is FormatException || e is OverflowException || e is PrecisionException)
                {
                    throw new InvalidJsonException($"Can't decode `{field}` from `{value}`", e);
                }
                so.Fields[field] = st;
            }
            return so;
        }

        /// <summary>
        /// Builds an STArray from JSON, carrying <paramref name="strict"/> into every element.
        /// </summary>
        /// <remarks>
        /// Arrays are how the common case is reached: <c>Memos</c>, <c>Signers</c> and the rest
        /// hold objects, so a member inside <c>Memos[0].Memo</c> is two levels down and was the
        /// original report on this.
        /// </remarks>
        internal static StArray ParseArray(JsonNode token, ProtocolDefinitions definitions, bool strict, JsonNode root)
        {
            StArray array = new StArray();
            foreach (JsonNode element in token.AsArray())
            {
                array.Add(ParseObject(element, definitions, strict, root));
            }
            return array;
        }

        /// <summary>
        /// The place of a member as <c>HookParameters[0].HookParameter.Name</c>. It is worked out from the JSON only
        /// after the member was refused, so parsing itself does not pay for it.
        /// </summary>
        private static string PathOf(JsonNode parent, JsonNode root, string member)
        {
            string path = parent.GetPath().Substring(root.GetPath().Length).TrimStart('.');
            return path.Length == 0 ? member : path + "." + member;
        }

        /// <inheritdoc />
        public void ToBytes(IBytesSink to)
        {
            ToBytes(to, null);
        }

        /// <inheritdoc />
        public JsonNode ToJson()
        {
            return ToJsonObject();
        }
        /// <summary>
        /// UInt64 fields flagged kSmdBaseTen in rippled sfields.macro — their JSON
        /// representation is a base-ten decimal string, unlike the default hex.
        /// </summary>
        internal static readonly HashSet<string> BaseTenUint64Fields = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "MaximumAmount",
            "OutstandingAmount",
            "MPTAmount",
            "LockedAmount",
            "ConfidentialOutstandingAmount",
        };

        /// <summary>
        /// Get the JSON interpretation of this.bytes
        /// </summary>
        public JsonObject ToJsonObject()
        {
            JsonObject json = new JsonObject();
            foreach (KeyValuePair<Field, ISerializedType> pair in Fields)
            {
                Definitions.Own(pair.Key);
                ISerializedType value = OwnValue(pair.Key, pair.Value);
                if (value is Uint64 u64 && Definitions.IsDecimalUInt64(pair.Key))
                {
                    json[(string)pair.Key] = JsonValue.Create(u64.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (Definitions.NamedPermissions
                         && string.Equals(pair.Key.Name, FieldCodecs.PermissionValueFieldName, StringComparison.Ordinal)
                         && value is Uint32 permission
                         && Definitions.Permissions.TryGetName(permission.Value, out string permissionName))
                {
                    // Matches rippled's STUInt32::getJson, which reports the name whenever it
                    // resolves one and the number otherwise.
                    json[(string)pair.Key] = JsonValue.Create(permissionName);
                }
                else
                {
                    json[(string)pair.Key] = value.ToJson();
                }
            }
            return json;
        }
        /// <summary> to bytes Sink </summary>
        /// <param name="to"> bytes Sink container</param>
        /// <param name="p">field selector</param>
        public void ToBytes(IBytesSink to, Func<Field, bool> p)
        {
            var serializer = new BinarySerializer(to);
            foreach (KeyValuePair<Field, ISerializedType> pair in Fields.OrderBy(pair => pair.Key.Ordinal))
            {
                // What is signed, and whether it is written at all, goes by the field of this network. The key can be
                // another object with the same name and code and other flags.
                Field field = Definitions.Own(pair.Key);
                if (!field.IsSerialised || (p != null && !p(field)))
                {
                    continue;
                }
                serializer.Add(field, OwnValue(field, pair.Value));
            }
        }

        /// <summary>
        /// The value to write for a field. It refuses a type code, a nested object or a currency that means something else
        /// on this network, and gives this network's entry for a type code that means the same: the entry of another
        /// one can follow other rules when written. An object of a parsed set also refuses a value whose parts contradict
        /// each other; one of the XRP Ledger writes what it always did. <see cref="Fields"/> and the elements of an
        /// array can be changed without passing by this class, so the last check is where the bytes or the JSON are
        /// written.
        /// </summary>
        /// <exception cref="ProtocolMismatchException">The value belongs to another network.</exception>
        /// <exception cref="BinaryCodecException">The parts of the value contradict each other.</exception>
        private ISerializedType OwnValue(Field field, ISerializedType value)
        {
            switch (value)
            {
                case StObject nested:
                    RequireOwnObject(field, nested);
                    return nested;
                case StArray array:
                    foreach (StObject element in array)
                    {
                        RequireOwnObject(field, element);
                    }
                    return array;
                case TransactionType type:
                    return Definitions.Own(type);
                case LedgerEntryType type:
                    return Definitions.Own(type);
                case EngineResult result:
                    return Definitions.Own(result);
                case MptAmount mpt:
                    // Its currency is a placeholder that is never written.
                    return mpt;
                case Amount amount:
                    RequireOwnCurrency(field, amount.Currency);
                    Require(amount.IsConsistent, field, "the kind of the value, the currency and the issuer do not agree");
                    return amount;
                case Issue issue:
                    RequireOwnIssue(field, issue);
                    return issue;
                case Currency currency:
                    RequireOwnCurrency(field, currency);
                    return currency;
                case PathSet paths:
                    // Null elements are left to the code that writes them, which has always been the one to fail.
                    foreach (Path path in paths)
                    {
                        if (path is null)
                            continue;
                        foreach (PathHop hop in path)
                        {
                            if (hop is null)
                                continue;
                            RequireOwnCurrency(field, hop.Currency);
                            RequireAccount(field, hop.Account);
                            RequireAccount(field, hop.Issuer);
                        }
                    }
                    return paths;
                case XChainBridgeType bridge:
                    RequireAccount(field, bridge.LockingChainDoor);
                    RequireOwnIssue(field, bridge.LockingChainIssue);
                    RequireAccount(field, bridge.IssuingChainDoor);
                    RequireOwnIssue(field, bridge.IssuingChainIssue);
                    return bridge;
                default:
                    return value;
            }
        }

        /// <param name="field">The field the currency is in.</param>
        /// <param name="currency">The currency, or <c>null</c> where the value has none, as an MPT issue.</param>
        private void RequireOwnCurrency(Field field, Currency currency)
        {
            if (currency != null && !currency.MeansTheSameIn(Definitions))
            {
                throw new ProtocolMismatchException(
                    $"The currency '{currency}' in '{field.Name}' was made for the network of {currency.NativeCode}. "
                    + $"Its bytes mean something else on the network of {Definitions.NativeCurrencyCode}, or were changed since.");
            }
        }

        private void RequireOwnIssue(Field field, Issue issue)
        {
            if (issue is null || issue.IsMpt)
                return;

            RequireOwnCurrency(field, issue.Currency);
            Require(issue.Currency.IsNative == (issue.Issuer is null), field, "only the native currency has no issuer");
            RequireAccount(field, issue.Issuer);
        }

        /// <summary>
        /// An account inside another value is twenty bytes without a length. The empty account, which a field of its own can
        /// hold, would shift everything after it.
        /// </summary>
        private void RequireAccount(Field field, AccountId account)
            => Require(account is null || !account.IsEmpty, field, "an account in it is empty");

        private void Require(bool condition, Field field, string problem)
        {
            if (!condition && !Definitions.IsBuiltIn)
            {
                throw new BinaryCodecException($"'{field.Name}' cannot be written: {problem}.");
            }
        }

        private void RequireOwnObject(Field field, StObject nested)
        {
            if (!ReferenceEquals(nested.Definitions, Definitions))
            {
                throw new ProtocolMismatchException(
                    $"The object in '{field.Name}' was made with the {nested.Definitions.NativeCurrencyCode} definitions, "
                    + $"and the one it is in with other {Definitions.NativeCurrencyCode} definitions.");
            }
        }
        /// <summary>
        /// Construct a STObject from a JSON object
        /// </summary>
        /// <param name="token">An object to include</param>
        [XrplFacade]
        public static implicit operator StObject(JsonNode token) => FromJson(token);
        /// <summary>
        /// Construct a STObject from a hex string
        /// </summary>
        /// <param name="s">hex string</param>
        [XrplFacade]
        public static StObject FromHex(string s) => FromHex(s, ProtocolDefinitions.Xrpl);

        internal static StObject FromHex(string s, ProtocolDefinitions definitions)
        {
            return FromParser(new BufferParser(s, definitions));
        }
        /// <summary>
        /// check that object contains field
        /// </summary>
        /// <param name="field">field</param>
        /// <returns></returns>
        /// <exception cref="ProtocolMismatchException">
        /// The network of this object has no field with this name and code.
        /// </exception>
        public bool Has(Field field)
        {
            return Fields.ContainsKey(OwnKey(field));
        }

        /// <summary>
        /// The key under which this object keeps a field. A field of another network can have the code of a different
        /// one here, so taking it by code alone would answer with that other field.
        /// </summary>
        private Field OwnKey(Field field)
            => Definitions.Own(field ?? throw new ArgumentNullException(nameof(field)));
        /// <summary>
        /// Signing this data
        /// </summary>
        /// <returns></returns>
        public byte[] SigningData()
        {
            var list = new BytesList();
            list.Put(HashPrefix.TransactionSig.Bytes());
            ToBytes(list, f => f.IsSigningField);
            return list.ToBytes();
        }
        /// <summary>
        /// this object to bytes array
        /// </summary>
        /// <returns></returns>
        public byte[] ToBytes()
        {
            var list = new BytesList();
            ToBytes(list, f => f.IsSerialised);
            return list.ToBytes();
        }
        /// <summary>
        /// add <see cref="AccountIdField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="AccountIdField"/>field</param>
        /// <returns></returns>
        public AccountId this[AccountIdField f]
        {
            get { return (AccountId)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="AmountField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="AmountField"/>field</param>
        /// <returns></returns>
        public Amount this[AmountField f]
        {
            get { return (Amount)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="BlobField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="BlobField"/>field</param>
        /// <returns></returns>
        public Blob this[BlobField f]
        {
            get { return (Blob)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Hash128Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Hash128Field"/>field</param>
        /// <returns></returns>
        public Hash128 this[Hash128Field f]
        {
            get { return (Hash128)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Hash160Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Hash160Field"/>field</param>
        /// <returns></returns>
        public Hash160 this[Hash160Field f]
        {
            get { return (Hash160)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Hash192Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Hash192Field"/>field</param>
        /// <returns></returns>
        public Hash192 this[Hash192Field f]
        {
            get { return (Hash192)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Hash256Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Hash256Field"/>field</param>
        /// <returns></returns>
        public Hash256 this[Hash256Field f]
        {
            get { return (Hash256)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="PathSetField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="PathSetField"/>field</param>
        /// <returns></returns>
        public PathSet this[PathSetField f]
        {
            get { return (PathSet)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="StArrayField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="StArrayField"/>field</param>
        /// <returns></returns>
        public StArray this[StArrayField f]
        {
            get { return (StArray)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="StObjectField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="StObjectField"/>field</param>
        /// <returns></returns>
        public StObject this[StObjectField f]
        {
            get { return (StObject)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Uint16Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Uint16Field"/>field</param>
        /// <returns></returns>
        public Uint16 this[Uint16Field f]
        {
            get { return (Uint16)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="LedgerEntryTypeField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="LedgerEntryTypeField"/>field</param>
        /// <returns></returns>
        public LedgerEntryType this[LedgerEntryTypeField f]
        {
            get { return (LedgerEntryType)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value is null ? null : Definitions.Own(value); }
        }
        /// <summary>
        /// add <see cref="TransactionTypeField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="TransactionTypeField"/>field</param>
        /// <returns></returns>
        public TransactionType this[TransactionTypeField f]
        {
            get { return (TransactionType)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value is null ? null : Definitions.Own(value); }
        }
        /// <summary>
        /// add <see cref="Uint32Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Uint32Field"/>field</param>
        /// <returns></returns>
        public Uint32 this[Uint32Field f]
        {
            get { return (Uint32)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Uint64Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Uint64Field"/>field</param>
        /// <returns></returns>
        public Uint64 this[Uint64Field f]
        {
            get { return (Uint64)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="Uint8Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Uint8Field"/>field</param>
        /// <returns></returns>
        public Uint8 this[Uint8Field f]
        {
            get { return (Uint8)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// add <see cref="EngineResultField"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="EngineResultField"/>field</param>
        /// <returns></returns>
        public EngineResult this[EngineResultField f]
        {
            get { return (EngineResult)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value is null ? null : Definitions.Own(value); }
        }
        /// <summary>
        /// add <see cref="Vector256Field"/> field to this object
        /// </summary>
        /// <param name="f"><see cref="Vector256Field"/>field</param>
        /// <returns></returns>
        public Vector256 this[Vector256Field f]
        {
            get { return (Vector256)Fields[OwnKey(f)]; }
            set { Fields[OwnKey(f)] = value; }
        }
        /// <summary>
        /// Set flag to this object
        /// </summary>
        /// <param name="flags">flag</param>
        /// <returns></returns>
        public StObject SetFlag(uint flags)
        {
            Field field = Definitions.FlagsField;
            if (Fields.TryGetValue(field, out ISerializedType current))
            {
                flags |= (Uint32)current;
            }
            Fields[field] = new Uint32(flags);
            return this;
        }
    }

    internal static class Extensions
    {
        internal static StObject FilterIsSigning(this StObject sto)
        {
            var filtered = new SortedDictionary<Field, ISerializedType>(FieldKeyComparer.Instance);
            foreach (var field in sto.Fields)
            {
                Field own = sto.Definitions.Own(field.Key);
                if (own.IsSigningField)
                {
                    filtered.Add(own, field.Value);
                }
            }
            sto.Fields = filtered;
            return sto;
        }

        internal static byte[] Bytes(this HashPrefix hp)
        {
            return Bits.GetBytes((uint)hp);
        }
    }
}