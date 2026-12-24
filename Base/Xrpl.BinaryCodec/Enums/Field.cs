using System;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Types;

namespace Xrpl.BinaryCodec.Enums
{
    public partial class Field : EnumItem
    {
        #region members
        public readonly bool IsSigningField;
        public readonly bool IsSerialised;
        public readonly bool IsVlEncoded;
        public readonly int NthOfType;
        public readonly FieldType Type;
        /// <summary>
        /// The bytes that stand before a value of this field, for information. The array can be changed and the codec never
        /// reads it: a header is always computed from the code of the field.
        /// </summary>
        public readonly byte[] Header;

        // The delegates a caller assigned, and the adapters over the codec's own table that are handed out while
        // nothing is assigned. A racing first read creates two adapters that do the same.
        private FromJson _customFromJson;
        private FromParser _customFromParser;
        private FromJson _fromJsonAdapter;
        private FromParser _fromParserAdapter;

        /// <summary>
        /// Builds a value of this field from JSON with the XRP Ledger's definitions. A delegate assigned here replaces
        /// the codec's own.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The field belongs to a parsed definitions set, or no value can have its type.
        /// </exception>
        public FromJson FromJson
        {
            [XrplFacade]
            get
            {
                ThrowIfParsed();
                return _customFromJson ?? (_fromJsonAdapter ??= XrplAdapter.FromJsonOf(this));
            }
            set
            {
                ThrowIfParsed();
                _customFromJson = value;
            }
        }

        /// <summary>
        /// Reads a value of this field from binary, with the definitions of the parser. A delegate assigned here
        /// replaces the codec's own.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The field belongs to a parsed definitions set, or no value can have its type.
        /// </exception>
        public FromParser FromParser
        {
            [XrplFacade]
            get
            {
                ThrowIfParsed();
                return _customFromParser ?? (_fromParserAdapter ??= XrplAdapter.FromParserOf(this));
            }
            set
            {
                ThrowIfParsed();
                _customFromParser = value;
            }
        }

        /// <summary>The delegate assigned to <see cref="FromJson"/>, or <c>null</c>. Always <c>null</c> on a parsed field.</summary>
        internal FromJson CustomFromJson => _customFromJson;

        /// <summary>The delegate assigned to <see cref="FromParser"/>, or <c>null</c>. Always <c>null</c> on a parsed field.</summary>
        internal FromParser CustomFromParser => _customFromParser;

        /// <summary>The codec of a static field in the shape of the public delegates, which carry no definitions.</summary>
        [XrplFacade]
        private sealed class XrplAdapter
        {
            private readonly FieldCodec _codec;

            private XrplAdapter(FieldCodec codec)
            {
                _codec = codec;
            }

            public static FromJson FromJsonOf(Field field)
                => new XrplAdapter(ProtocolDefinitions.Xrpl.CodecOf(field)).ReadJson;

            public static FromParser FromParserOf(Field field)
                => new XrplAdapter(ProtocolDefinitions.Xrpl.CodecOf(field)).Read;

            private ISerializedType ReadJson(JsonNode token) => _codec.FromJson(token, ProtocolDefinitions.Xrpl, false);

            private ISerializedType Read(BinaryParser parser, int? hint) => _codec.FromParser(parser, hint);
        }

        #endregion

        // Thread-safe in practice: ??= runs only during CLR type initialization which is serialized.
        // Lazy<T> / static ctor cannot be used here because partial class field initializer ordering
        // across files (Field.cs vs Field.*.Generated.cs) is implementation-defined.
        private static Enumeration<Field> _values;
        public static Enumeration<Field> Values
        {
            [XrplFacade]
            get => _values ??= new Enumeration<Field>();
        }

        public Field(string name,
            int nthOfType,
            FieldType type,
            bool isSigningField=true,
            bool isSerialised=true) :
                base(name,
                    (type.Ordinal << 16 | nthOfType))
        {
            var valid = (nthOfType > 0) && nthOfType < 256 &&
                        type.Ordinal > 0 && type.Ordinal < 256;
            Type = type;
            IsSigningField = valid && isSigningField;
            IsSerialised = valid && isSerialised;
            NthOfType = nthOfType;
            IsVlEncoded = IsVlEncodedType();
            Header = CalculateHeader(type.Ordinal, nthOfType);
            Values.AddEnum(this);
        }

        private Field(string name, FieldType type, int nthOfType, bool isSigningField, bool isSerialised) :
                base(name, (type.Ordinal << 16 | nthOfType), isParsed: true)
        {
            Type = type;
            IsSigningField = isSigningField;
            IsSerialised = isSerialised;
            NthOfType = nthOfType;
            IsVlEncoded = IsVlEncodedType();
            Header = CalculateHeader(type.Ordinal, nthOfType);
        }

        /// <summary>
        /// A field of a parsed definitions set: frozen, and absent from <see cref="Values"/>. The caller is
        /// responsible for passing <paramref name="isSerialised"/> only with a type code and a number that fit a header.
        /// </summary>
        internal static Field CreateUnregistered(string name, int nthOfType, FieldType type,
            bool isSigningField, bool isSerialised)
        {
            return new Field(name, type, nthOfType, isSigningField, isSerialised);
        }

        private void ThrowIfParsed()
        {
            if (IsParsed)
            {
                throw new InvalidOperationException(
                    $"Field '{Name}' belongs to a parsed definitions set: its FromJson and FromParser are not available.");
            }
        }

        [XrplFacade]
        public static implicit operator Field(string s)
        {
            return Values[s];
        }

        // The serializer calls this with the parts of the code instead of reading the public Header array,
        // which any caller can overwrite.
        internal static byte[] CalculateHeader(int type, int nth)
        {
            if (type < 16)
            {
                if (nth < 16) // common type, common name
                    return new [] {(byte) ((type << 4) | nth)};
                // common type, uncommon name
                return new[] {(byte) (type << 4), (byte) nth};
            }
            if (nth < 16)
                // uncommon type, common name
                return new[] {(byte) nth, (byte) type};
            // uncommon type, uncommon name
            return new byte[] {0, (byte) type, (byte) nth};
        }

        private bool IsVlEncodedType()
        {
            return Type == FieldType.Vector256 ||
                   Type == FieldType.Blob ||
                   Type == FieldType.AccountId;
        }

        // ─── Special meta-fields (not in definitions.json FIELDS array) ─────

        public static readonly Field Transaction = new Field(nameof(Transaction), 1, FieldType.Transaction, isSigningField: false);
        public static readonly Field LedgerEntry = new Field(nameof(LedgerEntry), 1, FieldType.LedgerEntry, isSigningField: false);
        public static readonly Field Validation = new Field(nameof(Validation), 1, FieldType.Validation, isSigningField: false);
        public static readonly Field Metadata = new Field(nameof(Metadata), 1, FieldType.Metadata, isSigningField: false);

        // ─── Special Uint16 subtypes with custom FromJson/FromParser ─────────

        public static readonly EngineResultField TransactionResult = new EngineResultField(nameof(TransactionResult), 3);
        public static readonly TransactionTypeField TransactionType = new TransactionTypeField(nameof(TransactionType), 2);
        public static readonly LedgerEntryTypeField LedgerEntryType = new LedgerEntryTypeField(nameof(LedgerEntryType), 1);

        // ─── Sentinels ──────────────────────────────────────────────────────

        public static readonly Field Generic = new Field(nameof(Generic), 0, FieldType.Unknown, isSigningField: false);
        public static readonly Field Invalid = new Field(nameof(Invalid), -1, FieldType.Unknown, isSigningField: false);

        // ─── Out-of-order / non-standard nth (not in definitions.json) ──────

        public static readonly Hash256Field hash = new Hash256Field(nameof(hash), 257, isSigningField: false);
        public static readonly Hash256Field index = new Hash256Field(nameof(index), 258, isSigningField: false);
        public static readonly AmountField taker_gets_funded = new AmountField(nameof(taker_gets_funded), 258, isSigningField: false);
        public static readonly AmountField taker_pays_funded = new AmountField(nameof(taker_pays_funded), 259, isSigningField: false);
        public static readonly AccountIdField Target = new AccountIdField(nameof(Target), 7);
        public static readonly StObjectField ObjectEndMarker = new StObjectField(nameof(ObjectEndMarker), 1);
        public static readonly StArrayField ArrayEndMarker = new StArrayField(nameof(ArrayEndMarker), 1);
    }
}
