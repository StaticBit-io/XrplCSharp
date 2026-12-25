using System;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Utils;

using Xrpl.AddressCodec;

namespace Xahau.Client;

/// <summary>What is checked of every request, whoever made it, before it is sent.</summary>
internal static class OutgoingRequest
{
    // The client gives the id. The credentials come from the options, which belong to one server. "method" is
    // another name for the command. Beside it, the node takes only the same text (ServerHandler.cpp:1719).
    private static readonly string[] Reserved = ["id", "method", "admin_user", "admin_password"];

    /// <summary>Checks a request. One that sends a transaction is written anew from what was checked.</summary>
    /// <returns>Its command.</returns>
    /// <exception cref="ArgumentException">It must not be sent to <paramref name="network"/>.</exception>
    /// <exception cref="Wallet.XahauTransactionException">The transaction in it must not be sent.</exception>
    internal static string Check(JsonObject request, XahauNetwork network)
    {
        if (request["command"] is not JsonValue value || !value.TryGetValue(out string? command) || command.Length == 0)
            throw new ArgumentException("A request needs the name of a command in 'command'.", nameof(request));

        foreach (string name in Reserved)
        {
            if (request.ContainsKey(name))
                throw new ArgumentException($"'{name}' cannot be set in a request: the client does that.", nameof(request));
        }

        CheckAddresses(request, network);
        if (command == "simulate")
            CheckUnsigned(request);
        if (OutgoingCheck.Concerns(command))
            OutgoingCheck.CheckRequest(command, request, network);
        return command;
    }

    /// <summary>
    /// Refuses a <c>simulate</c> with a signed transaction or a secret, whoever wrote it. The node refuses them too, but
    /// by then they have been sent.
    /// </summary>
    private static void CheckUnsigned(JsonObject request)
    {
        // The text that will be sent: a value in a request written by hand can wrap any object, which the nodes of the
        // tree do not show.
        using JsonDocument sent = JsonDocument.Parse(request.ToJsonString());
        CheckUnsignedMembers(sent.RootElement);
        foreach (JsonProperty member in sent.RootElement.EnumerateObject())
        {
            if (member.Name.Equals("tx_json", StringComparison.OrdinalIgnoreCase)
                && member.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            {
                throw new ArgumentException("'tx_json' has to be an object.", "request");
            }
            if (!member.Name.Equals("tx_blob", StringComparison.OrdinalIgnoreCase)
                || member.Value.ValueKind == JsonValueKind.Null)
                continue;
            JsonObject fields = member.Value.ValueKind == JsonValueKind.String
                    && XahauBinary.Decode(member.Value.GetString()!, out _) is JsonObject decoded
                ? decoded
                : throw new ArgumentException(
                    "The bytes in 'tx_blob' cannot be decoded, so it cannot be told that they hold no signature.",
                    "request");
            using JsonDocument bytes = JsonDocument.Parse(fields.ToJsonString());
            CheckUnsignedMembers(bytes.RootElement);
        }
    }

    private static void CheckUnsignedMembers(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                CheckUnsignedMembers(item);
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty member in element.EnumerateObject())
        {
            // Without the value: the message ends up in logs.
            if (Secrets.IsName(member.Name))
                throw new ArgumentException($"'{member.Name}' must not be sent with 'simulate'.", "request");
            if (member.Name.Equals("TxnSignature", StringComparison.OrdinalIgnoreCase)
                && !(member.Value.ValueKind == JsonValueKind.String && member.Value.ValueEquals("")))
            {
                throw new ArgumentException(
                    "'simulate' takes a transaction without a signature; a signed one can be submitted by anyone who sees it.",
                    "request");
            }
            CheckUnsignedMembers(member.Value);
        }
    }

    /// <summary>
    /// Refuses an X-address made for the other kind of network. It is looked for in every text at any depth: a field
    /// that a model does not know, or JSON written by hand, can hold one as well.
    /// </summary>
    private static void CheckAddresses(JsonNode? node, XahauNetwork network)
    {
        switch (node)
        {
            case JsonObject members:
                foreach ((string _, JsonNode? member) in members)
                    CheckAddresses(member, network);
                break;
            case JsonArray elements:
                foreach (JsonNode? element in elements)
                    CheckAddresses(element, network);
                break;
            case JsonValue value when value.TryGetValue(out string? text) && IsTestAddress(text) is bool isTest
                && isTest != network.IsTest:
                throw new ArgumentException(
                    $"The X-address {text} in '{node.GetPath()}' is for a {(isTest ? "test" : "main")} network, and this "
                    + $"client is for {network}.",
                    "request");
        }
    }

    /// <summary>The flag of an X-address; null for any other text.</summary>
    private static bool? IsTestAddress(string text)
    {
        // 35 bytes in base 58 with a fixed beginning. Without this every blob would be decoded to find out.
        if (text.Length is < 40 or > 50 || text[0] is not ('X' or 'T') || !XrplAddressCodec.IsValidXAddress(text))
            return null;

        return XrplAddressCodec.DecodeXAddress(text).Test;
    }
}
