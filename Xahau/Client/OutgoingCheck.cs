using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Keypairs;

namespace Xahau.Client;

/// <summary>A transaction in a request that sends it.</summary>
/// <param name="Hash">Its hash, calculated here.</param>
/// <param name="LastLedger">Its last ledger, if it has one.</param>
internal sealed record OutgoingTransaction(string Hash, uint? LastLedger);

/// <summary>
/// The last look at a transaction before it leaves, whoever signed it: it has to be readable, for this network, and one that
/// the wallet of this library would sign. <see cref="OutgoingRequest.Check"/> calls it for every request that sends one.
/// </summary>
/// <remarks>Places in the node are those of commit <c>22678ca</c>.</remarks>
internal static class OutgoingCheck
{
    private const string Multisigned = "submit_multisigned";

    // "inject" is for administrators and puts the bytes straight into the queue of the node (Submit.cpp:59).
    private static readonly string[] Commands = ["submit", Multisigned, "inject"];

    /// <summary>The one form of a SetManifest that the node takes: canonicalSetManifest, SetManifest.cpp:58.</summary>
    private static readonly string[] ManifestFields =
        ["TransactionType", "Account", "NetworkID", "Sequence", "Fee", "SigningPubKey", "TxnSignature", "Manifest"];

    /// <summary>Whether a command sends a transaction. Another spelling of one has been refused before.</summary>
    internal static bool Concerns(string command) => Commands.Contains(command, StringComparer.Ordinal);

    /// <summary>Checks a request that sends a transaction, and leaves in it nothing but what was checked.</summary>
    /// <param name="command">Its command.</param>
    /// <param name="request">The request. It is written anew, from its own text.</param>
    /// <param name="network">The network of the client.</param>
    /// <returns>The hash and the last ledger of the transaction.</returns>
    /// <exception cref="ArgumentException">The request has another form than the one that is allowed here.</exception>
    /// <exception cref="XahauTransactionException">The transaction must not be sent.</exception>
    internal static OutgoingTransaction CheckRequest(string command, JsonObject request, XahauNetwork network)
    {
        // Other members are ways to have the node sign (secret, seed, tx_json of submit), to have it make the transaction for
        // the network it is on itself (manifest), or to send one as text (tx with sig). None of them can be checked here.
        string holder = command == Multisigned ? "tx_json" : "tx_blob";
        string[] allowed = ["command", holder, "fail_hard", "api_version"];

        // The text and not the nodes: a value in a request written by hand can wrap any object, which its nodes do not show.
        using JsonDocument sent = JsonDocument.Parse(request.ToJsonString());
        Dictionary<string, JsonElement> members = new(StringComparer.Ordinal);
        foreach (JsonProperty member in sent.RootElement.EnumerateObject())
        {
            if (!allowed.Contains(member.Name, StringComparer.Ordinal))
            {
                throw Refuse(
                    $"'{command}' is sent with '{holder}', 'fail_hard' and 'api_version' only, and there is "
                    + $"'{TransactionInput.Join(string.Empty, member.Name)}'. A secret never goes to a node: sign with a {nameof(XahauWallet)}.");
            }
            if (!members.TryAdd(member.Name, member.Value))
                throw Refuse($"'{member.Name}' is there twice.");
        }
        if (!members.TryGetValue(holder, out JsonElement transaction))
            throw Refuse($"'{command}' needs a signed transaction in '{holder}'.");
        // The node takes every text for true, "false" too (asBool, Submit.cpp:47).
        if (members.TryGetValue("fail_hard", out JsonElement failHard)
            && failHard.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Refuse("'fail_hard' has to be true or false.");
        }

        JsonObject fields;
        JsonNode checkedTransaction;
        string bytes;
        if (holder == "tx_json")
        {
            fields = transaction.ValueKind == JsonValueKind.Object
                ? VerifyJson(JsonObject.Create(transaction)!, network)
                : throw Refuse("'tx_json' has to be an object.");
            checkedTransaction = fields;
            // The node makes the same ones of it, and the id is calculated from them.
            bytes = SigningRules.Encode(() => XahauBinary.Encode(fields));
        }
        else
        {
            string blob = transaction.ValueKind == JsonValueKind.String
                ? transaction.GetString()!
                : throw Refuse("'tx_blob' has to be a text.");
            fields = VerifyBlob(blob, network);
            checkedTransaction = JsonValue.Create(blob)!;
            bytes = blob;
        }
        OutgoingTransaction outgoing = new(
            XahauBinary.TransactionHash(bytes)!, fields["LastLedgerSequence"] is JsonNode last ? (uint)last.GetValue<long>() : null);

        List<KeyValuePair<string, JsonNode?>> written = new() { new("command", command), new(holder, checkedTransaction) };
        foreach (string name in new[] { "fail_hard", "api_version" })
        {
            // A truth value and a number of a small range: both were looked at, here and in OutgoingRequest.
            if (members.TryGetValue(name, out JsonElement value))
                written.Add(new(name, JsonNode.Parse(value.GetRawText())));
        }
        request.Clear();
        foreach ((string name, JsonNode? value) in written)
            request[name] = value;
        return outgoing;
    }

    /// <summary>Checks a transaction as bytes in hex, or as the JSON of <c>submit_multisigned</c>.</summary>
    /// <param name="blobOrJson">The transaction.</param>
    /// <param name="network">The network it has to be for.</param>
    /// <returns>Its fields, in the spelling of <see cref="SigningRules"/>.</returns>
    /// <exception cref="XahauTransactionException">It must not be sent. Its values are not in the message.</exception>
    internal static JsonObject Verify(string blobOrJson, XahauNetwork network)
    {
        if (!blobOrJson.AsSpan().TrimStart().StartsWith("{"))
            return VerifyBlob(blobOrJson, network);

        JsonObject json;
        try
        {
            json = JsonNode.Parse(blobOrJson)!.AsObject();
        }
        catch (JsonException)
        {
            // Without the cause, which quotes the text.
            throw XahauTransactionException.Value(string.Empty, "The transaction is not valid JSON.");
        }
        return VerifyJson(json, network);
    }

    internal static JsonObject VerifyBlob(string blob, XahauNetwork network)
    {
        JsonObject? fields = XahauBinary.DecodeTransaction(blob, out string? error);
        // The error stays out: it can hold what is in the bytes.
        if (fields is null || error is not null)
        {
            throw XahauTransactionException.Value(
                string.Empty,
                "The bytes are not a whole transaction that this version of the library can read. What cannot be checked is not sent.");
        }

        // The node calculates the id from the fields it has read. For bytes in another order that is not the id of the bytes,
        // and the transaction would be looked for under a wrong one.
        if (!string.Equals(SigningRules.Encode(() => XahauBinary.Encode(fields)), blob, StringComparison.OrdinalIgnoreCase))
            throw XahauTransactionException.Value(string.Empty, "The bytes are not written as the node writes a transaction.");

        bool isManifest = fields["TransactionType"] is JsonValue type && type.TryGetValue(out string? name) && name == "SetManifest";
        JsonObject transaction = isManifest ? CheckManifest(fields) : SigningRules.CheckDecoded(fields);
        if (transaction["NetworkID"]!.GetValue<long>() != network.Id)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.OtherNetwork, "NetworkID", $"The transaction is not for network {network}, which this client is for.");
        }
        if (isManifest)
            ManifestRelay.Verify(transaction["Manifest"]!.AsObject());
        else
            XahauWallet.RequireSigned(transaction);
        return transaction;
    }

    private static JsonObject VerifyJson(JsonObject json, XahauNetwork network)
    {
        JsonObject transaction = SigningRules.Check(TransactionInput.Copy(json), network);
        // TransactionSign.cpp:1000, and transactionSubmitMultiSigned below it.
        if (transaction["Signers"] is not JsonArray { Count: > 0 })
            throw XahauTransactionException.Field("Signers", "The transaction has no signatures of several signers.");
        if (transaction["SigningPubKey"]!.GetValue<string>().Length > 0)
            throw XahauTransactionException.Rule("SigningPubKey", "The field has to be empty when there are several signers.");
        XahauWallet.RequireSigned(transaction);
        return transaction;
    }

    /// <summary>
    /// A <c>SetManifest</c> has no signature of an account, so nobody signs it here; the keys of the validator signed what is
    /// in it, which <see cref="ManifestRelay.Verify"/> checks. <c>hasCanonicalSetManifestShape</c>, <c>SetManifest.cpp:91</c>.
    /// The amount of the fee depends on the ledger, and the node takes nothing for a wrong one.
    /// </summary>
    private static JsonObject CheckManifest(JsonObject fields)
    {
        JsonObject transaction = TransactionInput.Copy(fields);
        if (!transaction.ContainsKey("NetworkID"))
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.MissingNetwork, "NetworkID", "The field is missing, so the transaction is for no network.");
        }
        foreach ((string name, _) in transaction)
        {
            if (!ManifestFields.Contains(name, StringComparer.Ordinal))
                throw XahauTransactionException.Field(name, "The node takes no SetManifest with this field.");
        }
        foreach (string name in ManifestFields)
        {
            if (!transaction.ContainsKey(name))
                throw XahauTransactionException.Field(name, "SetManifest needs this field.");
        }

        TransactionFields own = new(transaction, string.Empty);
        if (own.Number("Sequence") != 0)
            throw own.Refuse("Sequence", "It has to be 0 in a SetManifest.");
        foreach (string name in new[] { "SigningPubKey", "TxnSignature" })
        {
            if (own.Size(name) != 0)
                throw own.Refuse(name, "It has to be empty in a SetManifest.");
        }
        Quantity fee = own.Amount("Fee");
        if (!fee.IsNative || fee.Sign <= 0)
            throw own.Refuse("Fee", "The fee is a number of drops of XAH.");

        TransactionFields manifest = new(transaction["Manifest"]!.AsObject(), "Manifest");
        SigningRules.RequirePublicKey(manifest, "PublicKey");
        if (XrplKeypairs.DeriveAddress(manifest.Text("PublicKey")) != own.Text("Account"))
            throw own.Refuse("Account", "It has to be the account of the master key in the manifest.");
        return transaction;
    }

    private static ArgumentException Refuse(string message) => new(message, "request");
}
