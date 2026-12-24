using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;

namespace Xrpl.BinaryCodec.Types
{
    /// <summary>Reads the value of a field from binary, with the definitions of the parser.</summary>
    internal delegate ISerializedType FieldReader(BinaryParser parser, int? hint);

    /// <summary>Builds the value of a field from JSON, with the definitions given.</summary>
    internal delegate ISerializedType FieldJsonReader(JsonNode token, ProtocolDefinitions definitions, bool strict);

    /// <summary>How the value of a field is read. It holds no definitions, so one instance serves every set.</summary>
    internal sealed class FieldCodec
    {
        public FieldCodec(FieldJsonReader fromJson, FieldReader fromParser)
        {
            FromJson = fromJson;
            FromParser = fromParser;
        }

        public FieldJsonReader FromJson { get; }

        public FieldReader FromParser { get; }
    }

    /// <summary>Chooses the codec of a field. <see cref="ProtocolDefinitions"/> keeps the choice for its own fields.</summary>
    internal static class FieldCodecs
    {
        /// <summary>The one UInt32 field whose JSON form can be a name: see <see cref="DelegatablePermissions"/>.</summary>
        internal const string PermissionValueFieldName = "PermissionValue";

        private const string TransactionTypeFieldName = "TransactionType";
        private const string LedgerEntryTypeFieldName = "LedgerEntryType";
        private const string TransactionResultFieldName = "TransactionResult";

        private static readonly FieldCodec TransactionTypeCodec = new FieldCodec(
            (token, definitions, _) => definitions.TransactionTypeFromJson(token),
            (parser, _) => parser.Definitions.ReadTransactionType(parser));

        private static readonly FieldCodec LedgerEntryTypeCodec = new FieldCodec(
            (token, definitions, _) => definitions.LedgerEntryTypeFromJson(token),
            (parser, _) => parser.Definitions.ReadLedgerEntryType(parser));

        private static readonly FieldCodec TransactionResultCodec = new FieldCodec(
            (token, definitions, _) => definitions.TransactionResultFromJson(token),
            (parser, _) => parser.Definitions.ReadTransactionResult(parser));

        // rippled's parser takes either form for this field, and a node's own responses carry the name, so a
        // document coming back from one has to encode unchanged.
        private static readonly FieldCodec NamedPermissionCodec = new FieldCodec(
            (token, definitions, _) => NamedPermissionFromJson(token, definitions),
            Uint32.FromParser);

        // The JSON form of a UInt64 depends on the field, and a string of digits alone is ambiguous between the two.
        private static readonly FieldCodec DecimalUInt64Codec = new FieldCodec(
            (token, _, _) => Uint64.FromJson(token, baseTen: true),
            Uint64.FromParser);

        private static readonly FieldCodec HexUInt64Codec = new FieldCodec(
            (token, _, _) => Uint64.FromJson(token, baseTen: false),
            Uint64.FromParser);

        // UInt64 is absent on purpose: Bind chooses between the two codecs above.
        private static readonly Dictionary<FieldType, FieldCodec> ByType = new Dictionary<FieldType, FieldCodec>
        {
            [FieldType.StObject] = new FieldCodec(StObject.FromJson, StObject.FromParser),
            [FieldType.StArray] = new FieldCodec(StArray.FromJson, StArray.FromParser),
            [FieldType.Uint8] = new FieldCodec((token, _, _) => Uint8.FromJson(token), Uint8.FromParser),
            [FieldType.Uint16] = new FieldCodec((token, _, _) => Uint16.FromJson(token), Uint16.FromParser),
            [FieldType.Uint32] = new FieldCodec((token, _, _) => Uint32.FromJson(token), Uint32.FromParser),
            [FieldType.Amount] = new FieldCodec((token, definitions, _) => Amount.FromJson(token, definitions), Amount.FromParser),
            [FieldType.Hash128] = new FieldCodec((token, _, _) => Hash128.FromJson(token), Hash128.FromParser),
            [FieldType.Hash160] = new FieldCodec((token, _, _) => Hash160.FromJson(token), Hash160.FromParser),
            [FieldType.Hash192] = new FieldCodec((token, _, _) => Hash192.FromJson(token), Hash192.FromParser),
            [FieldType.Hash256] = new FieldCodec((token, _, _) => Hash256.FromJson(token), Hash256.FromParser),
            [FieldType.AccountId] = new FieldCodec((token, _, _) => AccountId.FromJson(token), AccountId.FromParser),
            [FieldType.Blob] = new FieldCodec((token, _, _) => Blob.FromJson(token), Blob.FromParser),
            [FieldType.PathSet] = new FieldCodec((token, definitions, _) => PathSet.FromJson(token, definitions), PathSet.FromParser),
            [FieldType.Vector256] = new FieldCodec((token, _, _) => Vector256.FromJson(token), Vector256.FromParser),
            [FieldType.Issue] = new FieldCodec((token, definitions, _) => Issue.FromJson(token, definitions), Issue.FromParser),
            [FieldType.Currency] = new FieldCodec((token, definitions, _) => Currency.FromJson(token, definitions), Currency.FromParser),
            [FieldType.Number] = new FieldCodec((token, _, _) => NumberType.FromJson(token), NumberType.FromParser),
            [FieldType.Int32] = new FieldCodec((token, _, _) => Int32Type.FromJson(token), Int32Type.FromParser),
            [FieldType.Int64] = new FieldCodec((token, _, _) => Int64Type.FromJson(token), Int64Type.FromParser),
            [FieldType.XChainBridge] = new FieldCodec((token, definitions, _) => XChainBridgeType.FromJson(token, definitions), XChainBridgeType.FromParser),
        };

        /// <summary>
        /// The codec of a field. The fields with a table of names are recognized by name, because a parsed set has
        /// no field objects of the special classes, and by class, because a caller can give its own field of such a
        /// class any name.
        /// </summary>
        /// <exception cref="InvalidOperationException">No value can have the type of the field.</exception>
        public static FieldCodec Bind(Field field, ProtocolDefinitions definitions)
        {
            FieldType type = field.Type;
            if (field is TransactionTypeField || (type == FieldType.Uint16 && IsNamed(field, TransactionTypeFieldName)))
                return TransactionTypeCodec;
            if (field is LedgerEntryTypeField || (type == FieldType.Uint16 && IsNamed(field, LedgerEntryTypeFieldName)))
                return LedgerEntryTypeCodec;
            if (field is EngineResultField || (type == FieldType.Uint8 && IsNamed(field, TransactionResultFieldName)))
                return TransactionResultCodec;
            if (type == FieldType.Uint32 && definitions.NamedPermissions && IsNamed(field, PermissionValueFieldName))
                return NamedPermissionCodec;
            if (type == FieldType.Uint64)
                return definitions.IsDecimalUInt64(field) ? DecimalUInt64Codec : HexUInt64Codec;
            if (ByType.TryGetValue(type, out FieldCodec codec))
                return codec;

            throw new InvalidOperationException(
                $"No FromJson/FromParser dispatch registered for field '{field.Name}' (type: {type.Name}).");
        }

        private static bool IsNamed(Field field, string name) => string.Equals(field.Name, name, StringComparison.Ordinal);

        /// <summary>
        /// Reads a PermissionValue given as a name, a number, or a number written as a string.
        /// </summary>
        private static ISerializedType NamedPermissionFromJson(JsonNode token, ProtocolDefinitions definitions)
        {
            if (token.GetValueKind() == JsonValueKind.String)
            {
                string name = token.GetValue<string>();
                if (!definitions.Permissions.TryParse(name, out uint value))
                {
                    throw new InvalidJsonException(
                        $"Can't decode `{PermissionValueFieldName}` from `{name}`");
                }

                return new Uint32(value);
            }

            return Uint32.FromJson(token);
        }
    }
}
