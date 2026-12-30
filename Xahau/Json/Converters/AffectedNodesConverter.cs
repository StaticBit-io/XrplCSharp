using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Metadata;

namespace Xahau.Json.Converters;

/// <summary>The nodes of metadata. The serializer alone would let a <c>null</c> among them pass.</summary>
internal sealed class AffectedNodesConverter : JsonConverter<IReadOnlyList<AffectedNode>>, IStrictShape
{
    private static readonly string[] Kinds = { "CreatedNode", "ModifiedNode", "DeletedNode" };

    private static readonly string[] Parts = { "NewFields", "FinalFields", "PreviousFields" };

    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        walker.Walk(element, typeof(List<AffectedNode>), path);
        if (element.ValueKind != JsonValueKind.Array)
            return;

        // The contract of a node stops at its fields: what class they are of is said beside them.
        int index = 0;
        foreach (JsonElement node in element.EnumerateArray())
        {
            string place = $"{path}[{index++}]";
            foreach (string kind in Kinds)
            {
                if (node.ValueKind != JsonValueKind.Object
                    || !node.TryGetProperty(kind, out JsonElement body)
                    || body.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                // The node writes the number of a type that it has no name for.
                string? type = body.TryGetProperty("LedgerEntryType", out JsonElement name)
                    ? name.ValueKind switch
                    {
                        JsonValueKind.String => name.GetString(),
                        JsonValueKind.Number => name.GetRawText(),
                        _ => null,
                    }
                    : null;
                bool described = false;
                foreach (string part in Parts)
                {
                    if (body.TryGetProperty(part, out JsonElement fields) && fields.ValueKind == JsonValueKind.Object)
                    {
                        described = true;
                        LedgerEntryConverter.WalkPart(fields, type, $"{place}.{kind}.{part}", walker);
                    }
                }
                // A node that was only touched can come without fields; its type has to be known all the same.
                if (!described)
                    LedgerEntryConverter.WalkType(type, $"{place}.{kind}", walker);
            }
        }
    }

    public override IReadOnlyList<AffectedNode> Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        List<AffectedNode> nodes = JsonSerializer.Deserialize<List<AffectedNode>>(ref reader, options)!;
        return nodes.Contains(null!) ? throw new JsonException("A node cannot be null.") : nodes;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<AffectedNode> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (AffectedNode node in value)
            JsonSerializer.Serialize(writer, node, options);
        writer.WriteEndArray();
    }
}
