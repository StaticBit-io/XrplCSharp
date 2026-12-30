using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>Splits what a node and the source say into the two files of the library.</summary>
internal static partial class ProtocolSnapshot
{
    /// <summary>The members of <c>server_definitions</c> that are the same on every node of one release.</summary>
    private static readonly string[] Sections =
    {
        "TYPES", "FIELDS", "LEDGER_ENTRY_TYPES", "TRANSACTION_TYPES", "TRANSACTION_RESULTS", "TRANSACTION_FLAGS",
        "TRANSACTION_FLAGS_INDICES", "HOOK", "native_currency_code",
    };

    internal static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static JsonObject StaticSections(JsonObject answer, List<string> warnings)
    {
        foreach ((string name, _) in answer)
        {
            if (!Sections.Contains(name) && name is not ("features" or "hash" or "status"))
                warnings.Add($"server_definitions has a section the tool does not know: {name}.");
        }

        JsonObject result = new JsonObject();
        foreach (string name in Sections)
        {
            result[name] = answer[name]?.DeepClone()
                ?? throw new InvalidOperationException($"server_definitions has no {name}.");
        }
        return result;
    }

    /// <summary>
    /// The amendments of a node's answer. The state is the node's, retirement is that of <c>features.macro</c>, and
    /// every place where the two, or the ledger, disagree is added to <paramref name="warnings"/>.
    /// </summary>
    /// <param name="features">The <c>features</c> of <c>server_definitions</c>.</param>
    /// <param name="ledger">Ids in the <c>Amendments</c> object of the ledger.</param>
    /// <param name="featuresMacro">The text of <c>features.macro</c>.</param>
    /// <param name="warnings">Receives the disagreements.</param>
    internal static IReadOnlyList<XahauAmendment> Amendments(
        JsonObject features, IReadOnlyCollection<string> ledger, string featuresMacro, List<string> warnings)
    {
        HashSet<string> supported = Declaration().Matches(featuresMacro)
            .Where(m => m.Groups["supported"].Value == "yes")
            .Select(m => (m.Groups["kind"].Value == "FIX" ? "fix" : "") + m.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> retired = Retirement().Matches(featuresMacro)
            .Select(m => m.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);
        if (supported.Count == 0 || retired.Count == 0)
            throw new InvalidOperationException("features.macro has no amendments in the expected form.");
        // Writing such an answer would record that the network has none.
        if (features.Count == 0)
            throw new InvalidOperationException("The node lists no amendments.");

        HashSet<string> listed = ledger.ToHashSet(StringComparer.Ordinal);
        List<XahauAmendment> result = new List<XahauAmendment>();
        foreach ((string id, JsonNode? entry) in features)
        {
            string name = entry!["name"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"The node gives no name for the amendment {id}.");
            XahauAmendment amendment = new XahauAmendment(
                id,
                name,
                entry["enabled"]!.GetValue<bool>(),
                entry["ledger_enabled"]!.GetValue<bool>(),
                retired.Contains(name));
            result.Add(amendment);

            if (!supported.Contains(name) && !amendment.Retired)
                warnings.Add($"The node lists {name}, which features.macro does not register as supported.");
            if (amendment.EnabledInLedger != listed.Contains(id))
                warnings.Add($"{name} ({id}): the node says enabled in ledger = {amendment.EnabledInLedger}, the Amendments object disagrees.");
            if (amendment.Enabled != amendment.EnabledInLedger)
                warnings.Add($"{name}: enabled = {amendment.Enabled} and enabled in ledger = {amendment.EnabledInLedger}.");
        }

        foreach (string id in listed.Where(id => !features.ContainsKey(id)).Order(StringComparer.Ordinal))
            warnings.Add($"The Amendments object lists {id}, which the node does not describe.");

        HashSet<string> names = result.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string name in supported.Union(retired).Where(n => !names.Contains(n)).Order(StringComparer.Ordinal))
            warnings.Add($"features.macro registers {name}, which the node does not list.");

        // Their rules are in the code, yet the node reports them as not enabled.
        string[] off = result.Where(a => a.Retired && !a.Enabled).Select(a => a.Name).Order(StringComparer.Ordinal).ToArray();
        if (off.Length > 0)
            warnings.Add($"retired in features.macro (always on in the code), not enabled by the node: {string.Join(", ", off)}.");

        return result.OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex(@"^XRPL_(?<kind>FEATURE|FIX)\s*\(\s*(?<name>\w+)\s*,\s*Supported::(?<supported>\w+)", RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"^XRPL_RETIRE\s*\(\s*(?<name>\w+)\s*\)", RegexOptions.Multiline)]
    private static partial Regex Retirement();
}
