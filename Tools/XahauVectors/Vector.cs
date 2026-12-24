using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XahauVectorsTool;

/// <summary>One record of <c>Tests/Xahau.Tests/Vectors</c>.</summary>
/// <param name="Kind"><c>tx</c>, <c>meta</c> or <c>entry</c>.</param>
/// <param name="Type">The transaction type, or the ledger entry type of an <c>entry</c>.</param>
/// <param name="Network"><c>mainnet</c> or <c>testnet</c>.</param>
/// <param name="Ledger">The ledger it was read in.</param>
/// <param name="Hash">The transaction hash, or the index of a ledger object.</param>
/// <param name="Blob">The node's bytes in hex.</param>
/// <param name="Json">The node's JSON as it gave it.</param>
internal sealed record Vector(string Kind, string Type, string Network, uint Ledger, string Hash, string Blob, JsonNode Json)
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A JSON array with one vector on each line, so that a change to one is one line.</summary>
    internal static string ToFile(IReadOnlyList<Vector> vectors)
    {
        StringBuilder file = new StringBuilder("[\n");
        for (int i = 0; i < vectors.Count; i++)
        {
            Vector v = vectors[i];
            JsonObject line = new JsonObject
            {
                ["kind"] = v.Kind,
                ["type"] = v.Type,
                ["network"] = v.Network,
                ["ledger"] = v.Ledger,
                ["hash"] = v.Hash,
                ["blob"] = v.Blob,
                ["json"] = v.Json.DeepClone(),
            };
            file.Append(line.ToJsonString(Options)).Append(i < vectors.Count - 1 ? ",\n" : "\n");
        }
        return file.Append("]\n").ToString();
    }
}
