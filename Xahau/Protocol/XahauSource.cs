using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xahau.Protocol;

/// <summary>Where the embedded definitions come from, as <c>source.json</c> records it.</summary>
/// <param name="Release">Tag of the <c>xahaud</c> release.</param>
/// <param name="Commit">Commit the tag points at.</param>
/// <param name="BinarySha256">SHA-256 of the release binary.</param>
/// <param name="DefinitionsSha256">SHA-256 of <c>definitions.json</c> in the form of <see cref="Canonical"/>.</param>
/// <param name="NodeHash">The <c>hash</c> of the node's <c>server_definitions</c> answer. It covers the amendments too.</param>
/// <param name="LedgerIndex">
/// Validated ledger of the node that answered, at which the amendments were read. It is a mainnet index only when
/// <c>update</c> ran against mainnet; the release watch runs it against the stand.
/// </param>
/// <param name="Amendments">Every amendment the node listed.</param>
internal sealed record XahauSource(string Release, string Commit, string BinarySha256, string DefinitionsSha256,
    string NodeHash, uint LedgerIndex, IReadOnlyList<XahauAmendment> Amendments)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        // A release tag has a plus sign, which people should be able to read in the file.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Lazy<XahauSource> LazyCurrent =
        new(() => FromJson(XahauProtocol.ReadResource("Xahau.Protocol.source.json")));

    /// <summary>The record embedded in this library.</summary>
    internal static XahauSource Current => LazyCurrent.Value;

    /// <summary>Reads the record. Its list cannot be changed.</summary>
    internal static XahauSource FromJson(string json)
    {
        XahauSource read = JsonSerializer.Deserialize<XahauSource>(json, Options)
            ?? throw new InvalidOperationException("source.json is empty.");
        return read with { Amendments = read.Amendments.Frozen() };
    }

    internal string ToJson() => JsonSerializer.Serialize(this, Options) + "\n";

    /// <summary>
    /// Compact JSON with the keys of every object in ordinal order, so that the same content gives the same text
    /// whatever its layout. The order of arrays is content and stays.
    /// </summary>
    internal static string Canonical(string json) => Sorted(JsonNode.Parse(json))?.ToJsonString(CanonicalOptions) ?? "null";

    /// <summary>SHA-256, in lower case hex, of the canonical form of a definitions file.</summary>
    internal static string HashDefinitions(string json)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(json))));

    internal static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject source => new JsonObject(source
            .OrderBy(member => member.Key, StringComparer.Ordinal)
            .Select(member => KeyValuePair.Create(member.Key, Sorted(member.Value)))),
        JsonArray source => new JsonArray(source.Select(Sorted).ToArray()),
        _ => node?.DeepClone(),
    };
}

/// <summary>One amendment of Xahau mainnet.</summary>
/// <param name="Id">SHA-512Half of the name.</param>
/// <param name="Name">The name, such as <c>Hooks</c> or <c>fixPageCap</c>.</param>
/// <param name="Enabled">Whether the node applies its rules.</param>
/// <param name="EnabledInLedger">Whether the <c>Amendments</c> object of the ledger lists it.</param>
/// <param name="Retired">
/// Whether <c>features.macro</c> marks it <c>XRPL_RETIRE</c>: its rules are built into the code, and a node reports it
/// enabled only if the ledger happens to list it.
/// </param>
internal sealed record XahauAmendment(string Id, string Name, bool Enabled, bool EnabledInLedger, bool Retired);
