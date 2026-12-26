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

    /// <summary>Checks a request. It is written anew from its own text, so that what was checked is what is sent.</summary>
    /// <returns>Its command.</returns>
    /// <exception cref="ArgumentException">It must not be sent to <paramref name="network"/>.</exception>
    /// <exception cref="Wallet.XahauTransactionException">The transaction in it must not be sent.</exception>
    internal static string Check(JsonObject request, XahauNetwork network) => Check(request, network, out _);

    /// <inheritdoc cref="Check(JsonObject, XahauNetwork)" />
    /// <param name="request">The request.</param>
    /// <param name="network">The network of the client.</param>
    /// <param name="submitted">The transaction that the request sends; <c>null</c> when it sends none.</param>
    internal static string Check(JsonObject request, XahauNetwork network, out OutgoingTransaction? submitted)
    {
        submitted = null;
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
            submitted = OutgoingCheck.CheckRequest(command, request, network);
        else
            CheckMentioned(root, network, isSimulate: command == "simulate");
        return command;
    }

    [GeneratedRegex(@"\A[a-z0-9_]+\z")]
    private static partial Regex CommandName();

    private static ArgumentException Refuse(string message) => new(message, "request");

    /// <summary>
    /// Refuses a member that holds a secret, and a family seed or an address with a login wherever it stands, at any depth. No command that is sent takes one.
    /// The admin credentials are added after this, by the transport.
    /// </summary>
    private static void CheckSecrets(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    CheckSecrets(item);
                break;
            case JsonValueKind.Object:
                foreach (JsonProperty member in element.EnumerateObject())
                {
                    // Neither the value nor, for a seed, the name: the message ends up in logs.
                    if (Secrets.IsName(member.Name))
                        throw Refuse($"'{member.Name}' must not be sent: a secret never goes to a node.");
                    RefuseSecretText(member.Name);
                    CheckSecrets(member.Value);
                }
                break;
            case JsonValueKind.String:
                RefuseSecretText(element.GetString()!);
                break;
        }
    }

    private static void RefuseSecretText(string text)
    {
        if (Secrets.HasLogin(text))
            throw Refuse("There is an address with a user or a password in the request. It was not sent: a secret never goes to a node.");
        if (Secrets.IsSeed(text))
            throw Refuse("There is the seed of a key in the request. It was not sent: a secret never goes to a node.");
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
    /// Checks a transaction that a request is only about, as with <c>fee</c> and <c>simulate</c>: <c>tx_blob</c> and <c>tx_json</c> of the
    /// request itself. Whoever gets a signed one can submit it. So <c>simulate</c> takes none, and otherwise it has to be for this
    /// network. The placeholders of <see cref="FeeEstimate.Blob"/> are no signatures, but they come with the network too.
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
                string? error = null;
                JsonObject? fields = member.Value.ValueKind == JsonValueKind.String
                    ? XahauBinary.DecodeTransaction(member.Value.GetString()!, out error)
                    : null;
                if (fields is null || error is not null)
                    throw Refuse("The bytes in 'tx_blob' are not a whole transaction that can be read, so it cannot be told what they are.");
                using JsonDocument bytes = JsonDocument.Parse(fields.ToJsonString());
                CheckMentionedTransaction(bytes.RootElement, network, isSimulate);
            }
            else if (isSimulate && HasSignature(member.Value))
            {
                throw Signed();
            }
        }
    }

    private static void CheckMentionedTransaction(JsonElement transaction, XahauNetwork network, bool isSimulate)
    {
        bool namesNetwork = false;
        foreach (JsonProperty field in transaction.EnumerateObject())
        {
            if (!field.Name.Equals("NetworkID", StringComparison.OrdinalIgnoreCase))
                continue;
            namesNetwork = true;
            if (!(field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetUInt32(out uint id) && id == network.Id))
                throw Refuse($"The transaction is not for network {network}, which this client is for.");
        }
        if (!HasSignature(transaction))
            return;
        if (isSimulate)
            throw Signed();
        if (!namesNetwork)
            throw Refuse("The transaction is signed and names no network. On the main network of the XRP Ledger it can be valid like that.");
    }

    private static ArgumentException Signed()
        => Refuse("'simulate' takes a transaction without a signature; a signed one can be submitted by anyone who sees it.");

    /// <summary>Whether there is a <c>TxnSignature</c> that is not empty, at any depth.</summary>
    private static bool HasSignature(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray().Any(HasSignature),
        JsonValueKind.Object => element.EnumerateObject().Any(member =>
            member.Name.Equals("TxnSignature", StringComparison.OrdinalIgnoreCase)
                ? !(member.Value.ValueKind == JsonValueKind.String && member.Value.ValueEquals(""))
                : HasSignature(member.Value)),
        _ => false,
    };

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
