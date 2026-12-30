using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.BinaryCodec.Enums;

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
            if (Decode(transactionBlob, "tx_blob", place) is JsonElement decoded)
                CompareValues(fields, decoded, "tx", place);
            if (!entry.TryGetProperty("meta", out JsonElement meta) || !blob.TryGetProperty("meta_blob", out JsonElement metaBlob))
                Report("no metadata in one of the two", place);
            else if (Decode(metaBlob.GetString()!, "meta_blob", place) is JsonElement decodedMeta)
                CompareValues(meta, decodedMeta, "meta", place);
            CompareModels(read, bytes, place);
        }
    }

    /// <returns>What the codec reads from the bytes, or <c>null</c> when it refuses them, which is reported.</returns>
    private JsonElement? Decode(string blob, string member, string place)
    {
        try
        {
            return JsonSerializer.SerializeToElement(XahauProtocol.Codec.Decode(blob));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Report($"the codec refuses the bytes: {member}", $"{place}: {error.Message}");
            return null;
        }
    }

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

    /// <param name="json">What the node wrote.</param>
    /// <param name="bytes">What the codec read.</param>
    /// <param name="path">Where the two are, such as <c>meta.AffectedNodes[0]</c>.</param>
    /// <param name="place">The ledger and transaction, for the examples.</param>
    /// <param name="field">The name of the field, which says how it can be written; none for an element of a list.</param>
    private void CompareValues(JsonElement json, JsonElement bytes, string path, string place, string field = "")
    {
        if (json.ValueKind == JsonValueKind.Object && bytes.ValueKind == JsonValueKind.Object)
        {
            bool amount = IsTokenAmount(json) && IsTokenAmount(bytes);
            foreach (JsonProperty member in bytes.EnumerateObject())
            {
                // Version 2 of the API calls the amount of a payment DeliverMax.
                if (!(json.TryGetProperty(member.Name, out JsonElement stated)
                    || (path == "tx" && member.Name == "Amount" && json.TryGetProperty("DeliverMax", out stated))))
                {
                    Report($"only in the bytes: {path}.{member.Name}", $"{place} = {member.Value.GetRawText()}");
                }
                else if (!(amount && member.Name == "value" && SameAmount(json, stated, member.Value)))
                {
                    CompareValues(stated, member.Value, $"{path}.{member.Name}", place, member.Name);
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
        else if (!SameScalar(json, bytes, field))
        {
            Report($"differs: {path}", $"{place}: {json.GetRawText()} as JSON, {bytes.GetRawText()} from bytes");
        }
    }

    private static bool IsTokenAmount(JsonElement value)
        => value.TryGetProperty("currency", out _) && value.TryGetProperty("issuer", out _) && value.TryGetProperty("value", out _);

    /// <summary>
    /// The node and the codec can write the number of a token amount differently. The library says whether two are one
    /// number: its equality is exact, over all the range of the ledger, which a <see cref="decimal"/> does not cover.
    /// The currency and the issuer are compared as text like everything else.
    /// </summary>
    private static bool SameAmount(JsonElement amount, JsonElement first, JsonElement second)
    {
        XahauAmount? With(JsonElement value) => JsonSerializer.Deserialize<XahauAmount>(JsonSerializer.Serialize(
            new { currency = amount.GetProperty("currency"), issuer = amount.GetProperty("issuer"), value }));
        try
        {
            return With(first) == With(second);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Text has to be equal as it is. Only a field that the definitions call a 64-bit number is compared as one: the node
    /// writes it as short lower-case hex, the codec as 16 upper-case digits.
    /// </summary>
    private static bool SameScalar(JsonElement json, JsonElement bytes, string field)
    {
        if (json.ValueKind != bytes.ValueKind)
            return false;
        if (json.ValueKind != JsonValueKind.String)
            return json.GetRawText() == bytes.GetRawText();

        string left = json.GetString()!;
        string right = bytes.GetString()!;
        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;
        return XahauProtocol.Definitions.TryGetField(field, out Field definition)
            && definition.Type.Name == nameof(FieldType.Uint64)
            && ulong.TryParse(left, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong first)
            && ulong.TryParse(right, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong second)
            && first == second;
    }

    private void Report(string what, string example) => _findings.Add("JSON and bytes", what, example);
}
