using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Protocol;

/// <summary>
/// The fields of the objects that stand inside transactions, metadata and ledger objects, as <c>inner-objects.json</c>
/// records them for the pinned <c>xahaud</c> release. Tools/XahauProtocol generates that file from
/// <c>InnerObjectFormats.cpp</c>.
/// </summary>
/// <param name="Objects">Every inner object that has a format, in the order of the source.</param>
internal sealed record XahauInnerObjectTable(IReadOnlyList<XahauInnerObjectFormat> Objects)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly Lazy<XahauInnerObjectTable> LazyCurrent =
        new(() => FromJson(XahauProtocol.ReadResource("Xahau.Protocol.inner-objects.json")));

    /// <summary>The table embedded in this library.</summary>
    internal static XahauInnerObjectTable Current => LazyCurrent.Value;

    /// <summary><see cref="Objects"/> by name.</summary>
    [JsonIgnore]
    internal IReadOnlyDictionary<string, XahauInnerObjectFormat> ByName { get; } = Objects.ByName(format => format.Name);

    /// <summary>Reads the table. No collection in it can be changed.</summary>
    internal static XahauInnerObjectTable FromJson(string json)
    {
        XahauInnerObjectTable read = JsonSerializer.Deserialize<XahauInnerObjectTable>(json, Options)
            ?? throw new InvalidOperationException("inner-objects.json is empty.");
        return new XahauInnerObjectTable(
            read.Objects.Select(format => format with { Fields = format.Fields.Frozen() }).Frozen());
    }

    internal string ToJson() => JsonSerializer.Serialize(this, Options) + "\n";
}

/// <summary>One inner object.</summary>
/// <param name="Name">The name of the field that holds it, such as <c>SignerEntry</c>.</param>
/// <param name="Fields">Its fields.</param>
internal sealed record XahauInnerObjectFormat(string Name, IReadOnlyList<XahauField> Fields);
