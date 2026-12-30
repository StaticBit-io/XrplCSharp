using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;

namespace Xahau.Tests
{
    /// <summary>Brings the JSON of a node and the JSON of the codec to one form (design 4.4).</summary>
    internal static class NodeJson
    {
        /// <summary>What a node adds beside the serialized fields of an object.</summary>
        private static readonly string[] AddedByTheNode =
        {
            "hash", "date", "ledger_index", "ledger_hash", "close_time_iso", "inLedger", "validated", "ctid",
            "meta", "metaData", "DeliverMax", "delivered_amount",
        };

        /// <summary>
        /// The <c>UInt64</c> fields written in base ten. The library's list cannot be read from here, so a test asks its
        /// codec which fields those are and compares.
        /// </summary>
        internal static readonly string[] BaseTen = { "MaximumAmount", "OutstandingAmount", "MPTAmount" };

        /// <returns>A copy of <paramref name="json"/> in the common form.</returns>
        /// <exception cref="InvalidOperationException">
        /// <c>Amount</c> and <c>DeliverMax</c> are both there and differ.
        /// </exception>
        internal static JsonNode Normalize(JsonNode json, ProtocolDefinitions definitions)
        {
            JsonNode copy = json.DeepClone();
            if (copy is JsonObject members)
            {
                // API version 2 shows the Amount of a Payment as DeliverMax only.
                if (members["DeliverMax"] is JsonNode deliverMax)
                {
                    if (!members.ContainsKey("Amount"))
                        members["Amount"] = deliverMax.DeepClone();
                    else if (!JsonNode.DeepEquals(members["Amount"], deliverMax))
                        throw new InvalidOperationException(
                            $"Amount {members["Amount"]?.ToJsonString() ?? "null"} and DeliverMax {deliverMax.ToJsonString()} differ.");
                }
                foreach (string name in AddedByTheNode)
                    members.Remove(name);
            }
            NumberUInt64(copy, definitions);
            return copy;
        }

        /// <summary>
        /// Turns hexadecimal <c>UInt64</c> values into numbers at every depth: the node leaves out leading zeros and the
        /// codec does not.
        /// </summary>
        private static void NumberUInt64(JsonNode? node, ProtocolDefinitions definitions)
        {
            if (node is JsonObject members)
            {
                foreach (KeyValuePair<string, JsonNode?> member in members.ToList())
                {
                    if (definitions.TryGetField(member.Key, out Field field) && field.Type == FieldType.Uint64
                        && !BaseTen.Contains(member.Key)
                        && member.Value is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                    {
                        members[member.Key] = JsonValue.Create(
                            ulong.Parse(value.GetValue<string>(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        NumberUInt64(member.Value, definitions);
                    }
                }
            }
            else if (node is JsonArray elements)
            {
                foreach (JsonNode? element in elements)
                    NumberUInt64(element, definitions);
            }
        }
    }
}
