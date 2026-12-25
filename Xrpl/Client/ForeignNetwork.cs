#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Types;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Methods;

namespace Xrpl.Client;

/// <summary>What a node says about its network: the answer to <c>server_info</c> or <c>server_state</c>.</summary>
/// <param name="NetworkId">Null when the node names none, as some do on the main network.</param>
/// <param name="NativeCurrency">Null when the node names none. rippled does not.</param>
internal readonly record struct NodeIdentity(uint? NetworkId, string? NativeCurrency)
{
    /// <summary>
    /// The id alone is enough: the public gateway of the main network of Xahau names no currency. The currency alone is
    /// enough too: other networks run the same software under ids of their own.
    /// </summary>
    public bool IsForeign =>
        ForeignNetwork.IsForeign(NetworkId) || string.Equals(NativeCurrency, ForeignNetwork.NativeCode, StringComparison.Ordinal);

    /// <summary>Reads the <c>result</c> of an answer. What is missing or of another kind counts as not said.</summary>
    public static NodeIdentity Read(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            return default;

        uint? id = null;
        if ((result.TryGetProperty("info", out JsonElement info) || result.TryGetProperty("state", out info))
            && info.ValueKind == JsonValueKind.Object
            && info.TryGetProperty("network_id", out JsonElement number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetUInt32(out uint value))
        {
            id = value;
        }

        string? currency = result.TryGetProperty("native_currency_code", out JsonElement code) && code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;
        return new NodeIdentity(id, currency);
    }
}

/// <summary>
/// Refuses transactions for Xahau, whose codes for fields and transaction types are not the ones of this library.
/// </summary>
internal static class ForeignNetwork
{
    internal const uint MainNetwork = 21337;
    internal const uint TestNetwork = 21338;
    internal const string NativeCode = "XAH";

    /// <summary>What <c>OnWarning</c> gets as the warning.</summary>
    internal const string WarningCode = "foreignNetwork";

    private const string NetworkIdField = "NetworkID";
    private const string InnerTransactionsField = "RawTransactions";

    // The header of NetworkID, UInt32 number 1, and the two ids.
    private const string MainNetworkBytes = "2100005359";
    private const string TestNetworkBytes = "210000535A";

    private const string WhatToDo =
        "Xrpl signs and sends for the XRP Ledger only: the codes of fields and transaction types differ. " +
        "Use XahauWallet and XahauClient of the NuGet package Xahau.";

    internal static bool IsForeign(uint? networkId) => networkId is MainNetwork or TestNetwork;

    /// <summary>Whether a command hands a transaction to the node.</summary>
    internal static bool IsSubmission(string? command) => command is "submit" or "submit_multisigned";

    internal static ForeignNetworkException NodeRefusal(NodeIdentity node) =>
        new ForeignNetworkException(
            $"The node belongs to {Describe(node.NetworkId, node.NativeCurrency)}. {WhatToDo}", node.NetworkId, node.NativeCurrency);

    internal static string ReadingWarning(NodeIdentity node) =>
        $"The node belongs to {Describe(node.NetworkId, node.NativeCurrency)}. Reading as JSON works, but binary answers " +
        $"are decoded wrongly, and transactions are refused. {WhatToDo}";

    /// <summary>
    /// Refuses the node the client is connected to if it is known to belong to Xahau. Asks nobody, so a method can begin
    /// with it. An <see cref="IXrplClient"/> of the application answers for itself.
    /// </summary>
    /// <exception cref="ForeignNetworkException">The node belongs to Xahau.</exception>
    internal static void ThrowIfKnownForeign(this IXrplClient client) => (client as XrplClient)?.connection.ThrowIfKnownForeign();

    /// <summary>
    /// The same, and asks the node if it is not known. Without a connection there is nothing to refuse.
    /// </summary>
    /// <exception cref="ForeignNetworkException">The node belongs to Xahau.</exception>
    internal static async Task<long?> RequireXrplNodeAsync(this IXrplClient client, CancellationToken cancellationToken) =>
        client is XrplClient known
            ? await known.connection.RequireXrplNodeAsync(wait: false, known.ApiVersion, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Refuses a transaction whose <c>NetworkID</c>, or that of a transaction inside it, is one of Xahau.
    /// </summary>
    /// <exception cref="ForeignNetworkException">It is.</exception>
    internal static void ThrowIfForeign(IDictionary<string, object>? transaction)
    {
        if (transaction is null)
            return;

        if (transaction.TryGetValue(NetworkIdField, out object? id))
            ThrowIfForeignId(id);
        if (transaction.TryGetValue(InnerTransactionsField, out object? inners) && inners is not null)
            ThrowIfForeignInside(ToNode(inners));
    }

    /// <inheritdoc cref="ThrowIfForeign(IDictionary{string, object})"/>
    internal static void ThrowIfForeign(JsonObject? transaction)
    {
        if (transaction is null)
            return;

        if (transaction.TryGetPropertyValue(NetworkIdField, out JsonNode? id))
            ThrowIfForeignId(id);
        if (transaction.TryGetPropertyValue(InnerTransactionsField, out JsonNode? inners))
            ThrowIfForeignInside(inners);
    }

    /// <summary>
    /// The same for a blob. Of one that cannot be decoded only an id in its place near the start counts.
    /// </summary>
    /// <exception cref="ForeignNetworkException">The blob names Xahau.</exception>
    internal static void ThrowIfForeignBlob(string? blob)
    {
        if (blob is null)
            return;

        // First, because the codec of the XRP Ledger can fail on a transaction of Xahau.
        ThrowIfForeignId(ReadIdInItsPlace(blob));

        // Every blob with such an id has these bytes, so a transaction of the XRP Ledger is almost never decoded for this.
        if ((!blob.Contains(MainNetworkBytes, StringComparison.OrdinalIgnoreCase)
                && !blob.Contains(TestNetworkBytes, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        JsonObject? transaction;
        try
        {
            transaction = XrplBinaryCodec.Decode(blob) as JsonObject;
        }
        catch (Exception)
        {
            return;
        }

        ThrowIfForeign(transaction);
    }

    /// <summary>The same for what a <c>submit</c> or a <c>submit_multisigned</c> carries.</summary>
    /// <exception cref="ForeignNetworkException">The transaction names Xahau.</exception>
    internal static void ThrowIfForeignSubmission(object request)
    {
        if (request is SubmitRequest typed && request.GetType() == typeof(SubmitRequest))
        {
            ThrowIfForeignBlob(typed.TxBlob);
            return;
        }

        if (request is Dictionary<string, object> given)
        {
            if (given.TryGetValue("tx_blob", out object? hex) && hex is not null)
                ThrowIfForeignBlob(hex.ToString());
            if (given.TryGetValue("tx_json", out object? json) && json is not null)
            {
                if (json is IDictionary<string, object> transaction)
                    ThrowIfForeign(transaction);
                else
                    ThrowIfForeign(ToNode(json) as JsonObject);
            }

            return;
        }

        // By the type the object has: what is declared can be the base class of all requests.
        if (ToNode(request) is JsonObject fields)
            ThrowIfForeignFields(fields);
    }

    /// <summary>The same for a request as it will be written.</summary>
    /// <exception cref="ForeignNetworkException">The transaction names Xahau.</exception>
    internal static void ThrowIfForeignMessage(string json)
    {
        // The check of the object came first. This one is for an object that has changed since, and reads
        // the text only if one of the ids can be in it.
        if (Contains("21337") || Contains("21338") || Contains(MainNetworkBytes) || Contains(TestNetworkBytes))
            ThrowIfForeignFields(JsonNode.Parse(json) as JsonObject);

        bool Contains(string text) => json.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The name of the command as the node reads it: <c>command</c>, or <c>method</c> when there is none.
    /// </summary>
    internal static string? CommandOf<R>(R request)
    {
        switch (request)
        {
            case null:
                return null;
            case BaseRequest known:
                return known.Command;
            case Dictionary<string, object> given:
                return (given.TryGetValue("command", out object? name) || given.TryGetValue("method", out name)) ? name?.ToString() : null;
        }

        // A type of the application: only what is written says which member is the command.
        try
        {
            JsonObject? fields = JsonSerializer.SerializeToNode(request, XrplJsonOptions.Default) as JsonObject;
            return (fields?["command"] ?? fields?["method"])?.ToString();
        }
        catch (Exception)
        {
            // Writing it fails again when it is sent, and is reported there.
            return null;
        }
    }

    private static void ThrowIfForeignFields(JsonObject? fields)
    {
        if (fields is null)
            return;

        if (fields["tx_blob"] is JsonValue blob && blob.TryGetValue(out string? text))
            ThrowIfForeignBlob(text);
        ThrowIfForeign(fields["tx_json"] as JsonObject);
    }

    /// <summary>
    /// Reads the network id from its place: the fields of a transaction are sorted, and before this one there are only
    /// those of 16 bits, the transaction type first.
    /// </summary>
    private static uint? ReadIdInItsPlace(string blob)
    {
        if (!blob.StartsWith("12", StringComparison.Ordinal))
            return null;

        int position = 0;
        while (position + 1 < blob.Length && blob[position] == '1')
        {
            // The number of the field is in the header, or in a byte of its own when it is over 15.
            position += (blob[position + 1] == '0' ? 4 : 2) + 4;
        }

        return position + 10 <= blob.Length
            && blob.AsSpan(position, 2).SequenceEqual("21")
            && uint.TryParse(blob.AsSpan(position + 2, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint id)
                ? id
                : null;
    }

    private static void ThrowIfForeignInside(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                foreach (JsonNode? item in items)
                    ThrowIfForeignInside(item);
                break;
            case JsonObject fields:
                foreach ((string name, JsonNode? value) in fields)
                {
                    if (string.Equals(name, NetworkIdField, StringComparison.Ordinal))
                        ThrowIfForeignId(value);
                    else
                        ThrowIfForeignInside(value);
                }

                break;
        }
    }

    private static void ThrowIfForeignId(object? value)
    {
        if (ReadId(value) is uint id && IsForeign(id))
            throw new ForeignNetworkException($"The transaction is for {Describe(id, null)}. {WhatToDo}", id, nativeCurrency: null);
    }

    /// <summary>Reads the id as the codec would write it. A value the codec refuses is left to the codec.</summary>
    private static uint? ReadId(object? value)
    {
        if (value is null or uint)
            return (uint?)value;

        try
        {
            return ToNode(value) is JsonNode node ? (uint)Uint32.FromJson(node) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // What cannot be written as JSON fails later, where it always has, and with the same exception.
    private static JsonNode? ToNode(object value)
    {
        if (value is JsonNode node)
            return node;

        try
        {
            return JsonSerializer.SerializeToNode(value, value.GetType(), XrplJsonOptions.Default);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Describe(uint? networkId, string? currency) => (networkId, currency) switch
    {
        (MainNetwork, _) => "the main network of Xahau (network id 21337)",
        (TestNetwork, _) => "the test network of Xahau (network id 21338)",
        (uint id, _) => $"a Xahau network (network id {id}, native currency {currency})",
        _ => $"a Xahau network (native currency {currency})",
    };
}
