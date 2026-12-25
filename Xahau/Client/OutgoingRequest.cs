using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Utils;

using Xrpl.AddressCodec;

namespace Xahau.Client;

/// <summary>What is checked of every request, whoever made it, before it is sent.</summary>
internal static partial class OutgoingRequest
{
    /// <summary><c>apiMinimumSupportedVersion</c> and <c>apiMaximumSupportedVersion</c>, <c>ApiVersion.h:57-58</c>.</summary>
    private const uint FirstVersion = 1;
    private const uint LastVersion = 2;

    // The client gives the id. The credentials come from the options, which belong to one server. "method" is
    // another name for the command. Beside it, the node takes only the same text (ServerHandler.cpp:1719).
    private static readonly string[] Reserved = ["id", "method", "admin_user", "admin_password"];

    /// <summary>
    /// The commands with which a node gets a secret or makes one: <c>TransactionSign.cpp</c>, <c>PayChanClaim.cpp:54</c>,
    /// <c>WalletPropose.cpp</c>, <c>ValidationCreate.cpp:32</c>. Without a secret in the request, the last two answer with one.
    /// <c>submit</c> has a form of this kind too, which <see cref="OutgoingCheck"/> refuses.
    /// </summary>
    private static readonly string[] WithSecret = ["sign", "sign_for", "channel_authorize", "wallet_propose", "validation_create"];

    /// <summary>
    /// Members that hold the secret of a key, in small letters and without separators. The logins of <see cref="Secrets"/> are not
    /// here: <c>subscribe</c> with a <c>url</c> takes one for the server of the caller.
    /// </summary>
    private static readonly HashSet<string> SecretMembers = new(StringComparer.Ordinal)
    {
        "secret", "seed", "seedhex", "regularseed", "passphrase", "mnemonic", "privatekey", "secretkey",
        "masterkey", "masterseed", "masterseedhex", "validationkey", "validationprivatekey", "validationseed",
    };

    /// <summary>Checks a request. It is written anew from its own text, so that what was checked is what is sent.</summary>
    /// <returns>Its command.</returns>
    /// <exception cref="ArgumentException">It must not be sent to <paramref name="network"/>.</exception>
    /// <exception cref="Wallet.XahauTransactionException">The transaction in it must not be sent.</exception>
    internal static string Check(JsonObject request, XahauNetwork network)
    {
        // The text and not the nodes: a value in a request written by hand can wrap any object, which its nodes do not show, and
        // which can write something else the next time.
        using JsonDocument sent = JsonDocument.Parse(request.ToJsonString());
        JsonElement root = sent.RootElement;
        if (!root.TryGetProperty("command", out JsonElement name) || name.ValueKind != JsonValueKind.String
            || name.GetString() is not { Length: > 0 } command)
            throw Refuse("A request needs the name of a command in 'command'.");
        // Every command of the node is like this. Something in between may take another spelling for the same command, and the
        // checks below would not.
        if (!CommandName().IsMatch(command))
            throw Refuse("The name of a command has small letters, digits and underscores only.");
        if (WithSecret.Contains(command, StringComparer.Ordinal))
            throw Refuse($"'{command}' has the node work with a secret, which never leaves this library: sign with a XahauWallet.");

        foreach (string reserved in Reserved)
        {
            if (root.TryGetProperty(reserved, out _))
                throw Refuse($"'{reserved}' cannot be set in a request: the client does that.");
        }
        CheckSecrets(root);
        CheckVersion(root);

        JsonObject written = JsonNode.Parse(root.GetRawText())!.AsObject();
        request.Clear();
        foreach ((string member, JsonNode? value) in written.ToArray())
        {
            written.Remove(member);
            request[member] = value;
        }
        CheckAddresses(request, network);
        if (OutgoingCheck.Concerns(command))
            OutgoingCheck.CheckRequest(command, request, network);
        else
            CheckMentioned(root, network, isSimulate: command == "simulate");
        return command;
    }

    [GeneratedRegex(@"\A[a-z0-9_]+\z")]
    private static partial Regex CommandName();

    private static ArgumentException Refuse(string message) => new(message, "request");

    /// <summary>Refuses a member that holds a secret, at any depth. No command that is sent takes one.</summary>
    private static void CheckSecrets(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                CheckSecrets(item);
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty member in element.EnumerateObject())
        {
            string plain = new(member.Name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            // Without the value: the message ends up in logs.
            if (SecretMembers.Contains(plain))
                throw Refuse($"'{member.Name}' must not be sent: a secret never goes to a node.");
            CheckSecrets(member.Value);
        }
    }

    private static void CheckVersion(JsonElement request)
    {
        foreach (JsonProperty member in request.EnumerateObject())
        {
            if (member.NameEquals("api_version")
                && !(member.Value.ValueKind == JsonValueKind.Number && member.Value.TryGetUInt32(out uint version)
                    && version is >= FirstVersion and <= LastVersion))
            {
                throw Refuse($"'api_version' has to be a whole number from {FirstVersion} to {LastVersion}.");
            }
        }
    }

    /// <summary>
    /// Checks a transaction that a request is only about, as with <c>fee</c> and <c>simulate</c>. Whoever gets it can submit it if
    /// it is signed, so it has to be readable and must not be for another network. For <c>simulate</c> it must not be signed. For
    /// <c>fee</c> it has the placeholders of <see cref="FeeEstimate.Blob"/>, or whatever the caller put there.
    /// </summary>
    private static void CheckMentioned(JsonElement request, XahauNetwork network, bool isSimulate)
    {
        foreach (JsonProperty member in request.EnumerateObject())
        {
            if (member.Value.ValueKind == JsonValueKind.Null)
                continue;
            if (member.Name.Equals("tx_json", StringComparison.OrdinalIgnoreCase))
            {
                if (member.Value.ValueKind != JsonValueKind.Object)
                    throw Refuse("'tx_json' has to be an object.");
                CheckMentionedTransaction(member.Value, network, isSimulate);
            }
            else if (member.Name.Equals("tx_blob", StringComparison.OrdinalIgnoreCase))
            {
                JsonObject fields = member.Value.ValueKind == JsonValueKind.String
                        && XahauBinary.Decode(member.Value.GetString()!, out _) is JsonObject decoded
                    ? decoded
                    : throw Refuse("The bytes in 'tx_blob' cannot be decoded, so it cannot be told what they are.");
                using JsonDocument bytes = JsonDocument.Parse(fields.ToJsonString());
                CheckMentionedTransaction(bytes.RootElement, network, isSimulate);
            }
            else if (isSimulate)
            {
                CheckUnsigned(member.Value);
            }
        }
    }

    private static void CheckMentionedTransaction(JsonElement transaction, XahauNetwork network, bool isSimulate)
    {
        foreach (JsonProperty field in transaction.EnumerateObject())
        {
            // A missing one is filled in by the node, or is no reason not to ask: nobody can submit that transaction.
            if (field.Name.Equals("NetworkID", StringComparison.OrdinalIgnoreCase)
                && !(field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetUInt32(out uint id) && id == network.Id))
                throw Refuse($"The transaction is not for network {network}, which this client is for.");
        }
        if (isSimulate)
            CheckUnsigned(transaction);
    }

    /// <summary>
    /// Refuses a signature in a <c>simulate</c>. The node refuses it too, but by then it has been sent.
    /// </summary>
    private static void CheckUnsigned(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                CheckUnsigned(item);
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty member in element.EnumerateObject())
        {
            if (member.Name.Equals("TxnSignature", StringComparison.OrdinalIgnoreCase)
                && !(member.Value.ValueKind == JsonValueKind.String && member.Value.ValueEquals("")))
            {
                throw Refuse("'simulate' takes a transaction without a signature; a signed one can be submitted by anyone who sees it.");
            }
            CheckUnsigned(member.Value);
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
