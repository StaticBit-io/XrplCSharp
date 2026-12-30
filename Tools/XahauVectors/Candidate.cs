using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace XahauVectorsTool;

/// <summary>Something the node has that could become a vector.</summary>
/// <param name="Network">The network it is on.</param>
/// <param name="Type">The transaction type or ledger entry type.</param>
/// <param name="Ledger">The ledger it was read in.</param>
/// <param name="Hash">The transaction hash, or the index of a ledger object.</param>
/// <param name="Shape">The paths of its members, which tell different sets of fields apart.</param>
/// <param name="Size">Its length as text. The shorter of two equal candidates is taken.</param>
internal sealed record Candidate(string Network, string Type, uint Ledger, string Hash, HashSet<string> Shape, int Size)
{
    /// <summary>The node's JSON; not read yet for a ledger object.</summary>
    internal JsonNode? Json { get; init; }

    /// <summary>The node's bytes in hex; not read yet for a ledger object.</summary>
    internal string? Blob { get; init; }

    /// <summary>Adds the member paths of a value. Elements of an array share the path of the array.</summary>
    internal static void AddShape(JsonNode? node, string path, HashSet<string> shape)
    {
        if (node is JsonObject members)
        {
            foreach (KeyValuePair<string, JsonNode?> member in members)
            {
                string child = path.Length == 0 ? member.Key : path + "." + member.Key;
                shape.Add(child);
                // The code XRP is an ordinary token here and reads like the native currency of the other network.
                if (member.Key == "currency" && member.Value?.ToString() == "XRP")
                    shape.Add(child + "=XRP");
                AddShape(member.Value, child, shape);
            }
        }
        else if (node is JsonArray elements)
        {
            foreach (JsonNode? element in elements)
                AddShape(element, path, shape);
        }
    }
}
