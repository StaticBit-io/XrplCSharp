using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Json;

namespace Xahau.Models.Methods;

/// <summary><c>feature</c>: the amendments and their state. The answer is a <see cref="ServerFeaturesResponse"/>.</summary>
public sealed class ServerFeaturesRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ServerFeaturesRequest()
        : base("feature")
    {
    }

    /// <summary>The name or id of one amendment; <c>null</c> for all.</summary>
    [JsonPropertyName("feature")]
    public string? Feature { get; set; }
}

/// <summary>The answer to <c>feature</c>: the amendments by id, all of them or the one that was asked for.</summary>
[JsonConverter(typeof(ServerFeaturesConverter))]
public sealed class ServerFeaturesResponse
{
    /// <summary>The amendments by id.</summary>
    public IReadOnlyDictionary<string, XahauAmendment> Features { get; init; } =
        new Dictionary<string, XahauAmendment>(StringComparer.Ordinal);
}

/// <summary>One amendment.</summary>
public sealed class XahauAmendment
{
    /// <summary>Its name; <c>null</c> for one the node only knows by id.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>Whether this version of the node supports it.</summary>
    [JsonPropertyName("supported")]
    public bool? Supported { get; init; }

    /// <summary>Whether it is in force. In <c>server_definitions</c>, also when the node is configured to act as if it were.</summary>
    [JsonPropertyName("enabled")]
    public bool? Enabled { get; init; }

    /// <summary><c>true</c> for an amendment the node ignores; otherwise <c>null</c>.</summary>
    [JsonPropertyName("ignored")]
    public bool? Ignored { get; init; }

    /// <summary>The vote of the node against it, or <c>"Obsolete"</c>. Administrators only, and in <c>server_definitions</c>.</summary>
    [JsonPropertyName("vetoed")]
    public JsonElement? Vetoed { get; init; }

    /// <summary>How many trusted validators voted for it. Administrators only.</summary>
    [JsonPropertyName("count")]
    public uint? Count { get; init; }

    /// <summary>How many trusted validations were counted. Administrators only.</summary>
    [JsonPropertyName("validations")]
    public uint? Validations { get; init; }

    /// <summary>How many votes it needs. Administrators only.</summary>
    [JsonPropertyName("threshold")]
    public uint? Threshold { get; init; }

    /// <summary>Since when it has a majority, in seconds since 2000-01-01T00:00:00Z; only while it does.</summary>
    [JsonPropertyName("majority")]
    public uint? Majority { get; init; }

    /// <summary>Whether the ledger has it enabled; only in <c>server_definitions</c>.</summary>
    [JsonPropertyName("ledger_enabled")]
    public bool? LedgerEnabled { get; init; }
}

/// <summary>
/// All amendments come as <c>{"features": {id: ...}}</c>, a single one as <c>{id: ...}</c> with no member around it,
/// and with its <c>majority</c> beside it and not inside (<c>Feature1.cpp</c>).
/// </summary>
internal sealed class ServerFeaturesConverter : JsonConverter<ServerFeaturesResponse>, IStrictShape
{
    private const string All = "features";
    private const string Majority = "majority";

    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;
        if (element.TryGetProperty(All, out JsonElement list))
        {
            foreach (JsonProperty member in element.EnumerateObject())
            {
                if (member.Name != All)
                    walker.Unknown(path, member.Name);
            }
            element = list;
            path = path.Length == 0 ? All : path + "." + All;
        }
        foreach (JsonProperty amendment in element.EnumerateObject())
        {
            if (amendment.Value.ValueKind == JsonValueKind.Object)
                walker.Walk(amendment.Value, typeof(XahauAmendment), path.Length == 0 ? amendment.Name : $"{path}.{amendment.Name}");
            else if (amendment.Name != Majority || amendment.Value.ValueKind != JsonValueKind.Number)
                walker.Unknown(path, amendment.Name);
        }
    }

    public override ServerFeaturesResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        JsonElement result = JsonElement.ParseValue(ref reader);
        if (result.ValueKind != JsonValueKind.Object)
            throw new JsonException("The amendments are an object.");
        JsonElement? majority = null;
        if (result.TryGetProperty(All, out JsonElement list))
            result = list;
        else if (result.TryGetProperty(Majority, out JsonElement time) && time.ValueKind == JsonValueKind.Number)
            majority = time;
        Dictionary<string, XahauAmendment> features = new(StringComparer.Ordinal);
        foreach (JsonProperty amendment in result.EnumerateObject())
        {
            if (amendment.Value.ValueKind != JsonValueKind.Object)
                continue;
            JsonObject entry = JsonObject.Create(amendment.Value)!;
            if (majority is JsonElement since)
                entry[Majority] = JsonValue.Create(since);
            features[amendment.Name] = entry.Deserialize<XahauAmendment>(options)!;
        }
        return new ServerFeaturesResponse { Features = features };
    }

    public override void Write(Utf8JsonWriter writer, ServerFeaturesResponse value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName(All);
        JsonSerializer.Serialize(writer, value.Features, options);
        writer.WriteEndObject();
    }
}
