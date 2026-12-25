using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Examples.Explorer;

/// <summary>
/// The same ledger, read as JSON and as bytes. The library computes the id of each transaction from its bytes, and both
/// forms of the transaction and of its metadata have to say the same, as JSON and as the classes read them.
/// </summary>
internal sealed class BinaryCheck
{
    /// <summary>What the node adds to the JSON of metadata and the bytes do not hold.</summary>
    private static readonly string[] AddedToMetadata = { "delivered_amount" };

    private readonly Findings _findings;

    internal BinaryCheck(Findings findings) => _findings = findings;

    internal long Compared { get; private set; }

    /// <param name="ledger">The index, for the examples.</param>
    /// <param name="json">The answer with JSON.</param>
    /// <param name="fromJson">Its transactions as the library read them.</param>
    /// <param name="binary">The answer with bytes.</param>
    /// <param name="fromBytes">Its transactions as the library read them.</param>
    internal void Compare(
        uint ledger,
        JsonElement json,
        IReadOnlyList<XahauTransactionResponse> fromJson,
        JsonElement binary,
        IReadOnlyList<XahauTransactionResponse> fromBytes)
    {
        Dictionary<string, int> positions = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < fromBytes.Count; i++)
        {
            if (fromBytes[i].Hash is string hash)
                positions[hash] = i;
        }
        if (fromJson.Count != fromBytes.Count)
            Report("number of transactions", $"ledger {ledger}: {fromJson.Count} as JSON, {fromBytes.Count} as bytes");

        JsonElement transactions = json.GetProperty("ledger").GetProperty("transactions");
        JsonElement blobs = binary.GetProperty("ledger").GetProperty("transactions");
        for (int i = 0; i < fromJson.Count; i++)
        {
            XahauTransactionResponse read = fromJson[i];
            string place = $"ledger {ledger}, transaction {read.Hash}";
            // The library computes the id of a transaction it reads from bytes, so finding it here is the check of the hash.
            if (read.Hash is null || !positions.TryGetValue(read.Hash, out int position))
            {
                Report("no bytes with this hash", place);
                continue;
            }
            Compared++;
            XahauTransactionResponse bytes = fromBytes[position];
            JsonElement blob = blobs[position];
            string transactionBlob = blob.GetProperty("tx_blob").GetString()!;
            if (!string.Equals(XahauBinary.ReadTransaction(transactionBlob).Hash, read.Hash, StringComparison.OrdinalIgnoreCase))
                Report("hash of the bytes", place);

            JsonElement entry = transactions[i];
            JsonElement fields = entry.TryGetProperty("tx_json", out JsonElement held) ? held : entry;
            CompareValues(fields, Decode(transactionBlob), "tx", place);
            CompareValues(entry.GetProperty("meta"), Decode(blob.GetProperty("meta_blob").GetString()!), "meta", place);
            CompareModels(read, bytes, place);
        }
    }

    private static JsonElement Decode(string blob) => JsonSerializer.SerializeToElement(XahauProtocol.Codec.Decode(blob));

    private void CompareModels(XahauTransactionResponse json, XahauTransactionResponse bytes, string place)
    {
        Same("type", json.TransactionTypeName, bytes.TransactionTypeName);
        Same("class", json.GetType().Name, bytes.GetType().Name);
        Same("account", json.Account, bytes.Account);
        Same("result", json.Result, bytes.Result);
        Same("fee", json.Fee, bytes.Fee);
        Same("delivered amount", json.DeliveredAmount, bytes.DeliveredAmount);
        Same("hook executions", json.Meta?.HookExecutions?.Count, bytes.Meta?.HookExecutions?.Count);
        Same("affected nodes", json.Meta?.AffectedNodes?.Count, bytes.Meta?.AffectedNodes?.Count);

        void Same<T>(string what, T fromJson, T fromBytes)
        {
            if (!EqualityComparer<T>.Default.Equals(fromJson, fromBytes))
                Report($"class: {what}", $"{place}: {fromJson} as JSON, {fromBytes} from bytes");
        }
    }

    private void CompareValues(JsonElement json, JsonElement bytes, string path, string place)
    {
        if (json.ValueKind == JsonValueKind.Object && bytes.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty member in bytes.EnumerateObject())
            {
                // Version 2 of the API calls the amount of a payment DeliverMax.
                if (json.TryGetProperty(member.Name, out JsonElement stated)
                    || (path == "tx" && member.Name == "Amount" && json.TryGetProperty("DeliverMax", out stated)))
                {
                    CompareValues(stated, member.Value, $"{path}.{member.Name}", place);
                }
                else
                {
                    Report($"only in the bytes: {path}.{member.Name}", $"{place} = {member.Value.GetRawText()}");
                }
            }
            foreach (JsonProperty member in json.EnumerateObject())
            {
                if (bytes.TryGetProperty(member.Name, out _)
                    || (path == "tx" && member.Name == "DeliverMax" && bytes.TryGetProperty("Amount", out _))
                    || (path == "meta" && AddedToMetadata.Contains(member.Name)))
                {
                    continue;
                }
                Report($"only in the JSON: {path}.{member.Name}", $"{place} = {member.Value.GetRawText()}");
            }
        }
        else if (json.ValueKind == JsonValueKind.Array && bytes.ValueKind == JsonValueKind.Array
            && json.GetArrayLength() == bytes.GetArrayLength())
        {
            for (int i = 0; i < json.GetArrayLength(); i++)
                CompareValues(json[i], bytes[i], $"{path}[{i}]", place);
        }
        else if (!SameScalar(json, bytes))
        {
            Report($"differs: {path}", $"{place}: {json.GetRawText()} as JSON, {bytes.GetRawText()} from bytes");
        }
    }

    /// <summary>
    /// The node and the codec write some values in two ways: a 64-bit number as short lower-case hex and as 16 upper-case
    /// digits, and the number of a token amount in plain or scientific form.
    /// </summary>
    private static bool SameScalar(JsonElement json, JsonElement bytes)
    {
        if (json.ValueKind != bytes.ValueKind)
            return false;
        if (json.ValueKind != JsonValueKind.String)
            return json.GetRawText() == bytes.GetRawText();

        string left = json.GetString()!;
        string right = bytes.GetString()!;
        if (left == right)
            return true;
        // Hashes, keys and blobs are longer than 16 digits and have to be equal as they are.
        if (Math.Max(left.Length, right.Length) <= 16
            && left.All(char.IsAsciiHexDigit) && right.All(char.IsAsciiHexDigit)
            && string.Equals(left.TrimStart('0'), right.TrimStart('0'), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return decimal.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal first)
            && decimal.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal second)
            && first == second;
    }

    private void Report(string what, string example) => _findings.Add("JSON and bytes", what, example);
}
