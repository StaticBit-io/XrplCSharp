using System;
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
        public readonly byte[] Header;

        private FromJson _fromJson;
        private FromParser _fromParser;

        // Set for the fields of a parsed definitions set. Their delegates are unavailable until the codec can bind
        // them to that set: the ones StObject binds today mean XRPL.
        private readonly bool _isParsed;

        // Racy but idempotent: EnsureDispatch always sets the same delegates for a given field.
        public FromJson FromJson
        {
            get
            {
                ThrowIfParsed();
                if (_fromJson == null)
                    StObject.EnsureDispatch(this);
                return _fromJson;
            }
            set
            {
                ThrowIfParsed();
                _fromJson = value;
            }
        }

        // Racy but idempotent: EnsureDispatch always sets the same delegates for a given field.
        public FromParser FromParser
        {
            get
            {
                ThrowIfParsed();
                if (_fromParser == null)
                    StObject.EnsureDispatch(this);
                return _fromParser;
            }
            set
            {
                ThrowIfParsed();
                _fromParser = value;
            }
        }

        #endregion

        // Thread-safe in practice: ??= runs only during CLR type initialization which is serialized.
        // Lazy<T> / static ctor cannot be used here because partial class field initializer ordering
        // across files (Field.cs vs Field.*.Generated.cs) is implementation-defined.
        private static Enumeration<Field> _values;
        public static Enumeration<Field> Values => _values ??= new Enumeration<Field>();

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
                base(name, (type.Ordinal << 16 | nthOfType))
        {
            Type = type;
            IsSigningField = isSigningField;
            IsSerialised = isSerialised;
            NthOfType = nthOfType;
            IsVlEncoded = IsVlEncodedType();
            Header = CalculateHeader(type.Ordinal, nthOfType);
            _isParsed = true;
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
            if (_isParsed)
            {
                throw new InvalidOperationException(
                    $"Field '{Name}' belongs to a parsed definitions set: its FromJson and FromParser are not available.");
            }
        }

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
