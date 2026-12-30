using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Protocol;

/// <summary>
/// The ledger entry types of the pinned <c>xahaud</c> release with their fields and flags, as
/// <c>ledger-entries.json</c> records them. Tools/XahauProtocol generates that file from the sources of the release.
/// </summary>
/// <param name="CommonFields">The fields every type has, in the order of <c>LedgerFormats.cpp</c>.</param>
/// <param name="RemarkFlags">The bits of <c>Flags</c> of a remark, which any object can carry.</param>
/// <param name="Types">Every type of the definitions, ordered by code.</param>
internal sealed record XahauLedgerEntryTable(
    IReadOnlyList<XahauField> CommonFields,
    IReadOnlyDictionary<string, uint> RemarkFlags,
    IReadOnlyList<XahauLedgerEntryFormat> Types)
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

    private static readonly Lazy<XahauLedgerEntryTable> LazyCurrent =
        new(() => FromJson(XahauProtocol.ReadResource("Xahau.Protocol.ledger-entries.json")));

    /// <summary>The table embedded in this library.</summary>
    internal static XahauLedgerEntryTable Current => LazyCurrent.Value;

    /// <summary><see cref="Types"/> by the name an object has in <c>LedgerEntryType</c>.</summary>
    [JsonIgnore]
    internal IReadOnlyDictionary<string, XahauLedgerEntryFormat> ByName { get; } = Types.ByName(type => type.Name);

    /// <summary>Reads the table. No collection in it can be changed.</summary>
    internal static XahauLedgerEntryTable FromJson(string json)
    {
        XahauLedgerEntryTable read = JsonSerializer.Deserialize<XahauLedgerEntryTable>(json, Options)
            ?? throw new InvalidOperationException("ledger-entries.json is empty.");
        return new XahauLedgerEntryTable(
            read.CommonFields.Frozen(),
            read.RemarkFlags.Frozen(),
            read.Types
                .Select(type => type with { Fields = type.Fields.Frozen(), Flags = type.Flags.Frozen() })
                .Frozen());
    }

    internal string ToJson() => JsonSerializer.Serialize(this, Options) + "\n";
}

/// <summary>One ledger entry type.</summary>
/// <param name="Name">The name, such as <c>AccountRoot</c>.</param>
/// <param name="Code">The value of <c>LedgerEntryType</c> in the binary form.</param>
/// <param name="RpcName">The name <c>ledger_entry</c> and <c>account_objects</c> know the type by.</param>
/// <param name="Amendment">
/// The amendment without which no object of the type can exist, when that amendment is not enabled; otherwise
/// <see langword="null"/>. The sources do not say it, so it is that of the transaction that creates the object.
/// </param>
/// <param name="Fields">The fields of the type beside <see cref="XahauLedgerEntryTable.CommonFields"/>.</param>
/// <param name="Flags">The bits of <c>Flags</c> that <c>LedgerFormats.h</c> defines for the type.</param>
internal sealed record XahauLedgerEntryFormat(
    string Name,
    int Code,
    string RpcName,
    string? Amendment,
    IReadOnlyList<XahauField> Fields,
    IReadOnlyDictionary<string, uint> Flags);
