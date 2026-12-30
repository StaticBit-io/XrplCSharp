using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;

namespace Xahau.Tests
{
    /// <summary>
    /// Compares the C# types of the members of a model with the types of the fields in the definitions, in the nested
    /// objects too. A round trip does not show a property that is too wide or too narrow for its field, because the
    /// samples have small values.
    /// </summary>
    internal static class MemberTypes
    {
        /// <summary>The type of every field of the definitions, by name.</summary>
        internal static Dictionary<string, string> Defined()
            => JsonNode.Parse(XahauProtocol.DefinitionsJson)!["FIELDS"]!.AsArray()
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());

        /// <summary>The members that are declared by a class itself and are public.</summary>
        internal static IEnumerable<JsonPropertyInfo> Own(Type model)
            => XahauJsonOptions.Default.GetTypeInfo(model).Properties
                // The other names that a node has for a member belong to properties that are not public.
                .Where(property => property.AttributeProvider is PropertyInfo { GetMethod.IsPublic: true } member
                    && member.DeclaringType == model
                    && member.GetCustomAttribute<JsonIgnoreAttribute>() is null);

        /// <summary>Records what is wrong with these members and with what is inside them.</summary>
        internal static void Check(
            Type model, IEnumerable<JsonPropertyInfo> members, Dictionary<string, string> fields, List<string> wrong)
        {
            foreach (JsonPropertyInfo json in members)
            {
                PropertyInfo property = (PropertyInfo)json.AttributeProvider!;
                string where = $"{model.Name}.{property.Name}";
                if (!fields.TryGetValue(json.Name, out string? field))
                {
                    wrong.Add($"{where}: the definitions have no field {json.Name}.");
                    continue;
                }

                Type? attribute = property.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType;
                bool wrapped = property.GetCustomAttribute<WrappedListAttribute>() is not null;
                bool converted = property.GetCustomAttribute<JsonConverterAttribute>() is not null;
                Type? value = Nullable.GetUnderlyingType(property.PropertyType);
                // A member that every such object has is required on reading in place of being nullable.
                bool nullable = json.IsRequired
                    || value is not null
                    || (!property.PropertyType.IsValueType
                        && new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable);
                Type type = value ?? property.PropertyType;
                Type? item = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                    ? type.GetGenericArguments()[0]
                    : null;

                bool right = field switch
                {
                    "UInt8" => type == typeof(byte) && !converted,
                    "UInt16" => type == typeof(ushort) && !converted,
                    // Numbered settings and flags can be enumerations.
                    "UInt32" => (type == typeof(uint) || (type.IsEnum && Enum.GetUnderlyingType(type) == typeof(uint)))
                        && !converted,
                    // The return code of a hook has a sign, which the node stores in the top bit.
                    "UInt64" => (type == typeof(ulong) && attribute == typeof(HexUInt64Converter))
                        || (type == typeof(long) && attribute == typeof(HookReturnCodeConverter)),
                    "Blob" => (type == typeof(string) && !converted)
                        || (type == typeof(ReadOnlyMemory<byte>) && attribute == typeof(HexBytesConverter)),
                    "Hash128" or "Hash160" or "Hash192" or "Hash256" or "AccountID" or "Currency"
                        => type == typeof(string) && !converted,
                    "Amount" => type == typeof(XahauAmount) && !converted,
                    "Issue" => type == typeof(XahauIssue) && !converted,
                    "PathSet" => type == typeof(IReadOnlyList<IReadOnlyList<XahauPathStep>>) && !converted,
                    "Vector256" => type == typeof(IReadOnlyList<string>) && !converted,
                    "STArray" => item is not null && IsNestedObject(item) && wrapped,
                    // An emitted transaction is an object in a field, and is read as any transaction.
                    "STObject" => (IsNestedObject(type) || type == typeof(XahauTransactionResponse)) && !converted,
                    _ => false,
                };

                if (!right || !nullable)
                {
                    wrong.Add(
                        $"{where}: a {field} field as {property.PropertyType}, "
                            + $"{(nullable ? "nullable" : "not nullable")}, {attribute?.Name ?? "no"} converter.");
                }
                else if (field is "STArray" or "STObject" && type != typeof(XahauTransactionResponse))
                {
                    Check(item ?? type, Own(item ?? type), fields, wrong);
                }
            }
        }

        /// <summary>A class of the library for what is inside a field.</summary>
        private static bool IsNestedObject(Type type)
            => type.IsClass && type.IsSealed && type != typeof(string) && type.Assembly == typeof(XahauAmount).Assembly;
    }
}
