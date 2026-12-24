using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Metadata;

namespace Xahau.Json.Converters;

/// <summary>The nodes of metadata. The serializer alone would let a <c>null</c> among them pass.</summary>
internal sealed class AffectedNodesConverter : JsonConverter<IReadOnlyList<AffectedNode>>, IStrictShape
{
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
        => walker.Walk(element, typeof(List<AffectedNode>), path);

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
