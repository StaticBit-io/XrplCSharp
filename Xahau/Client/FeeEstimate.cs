using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.AddressCodec;

namespace Xahau.Client;

/// <summary>Has the node calculate what one transaction costs, and holds the result against the limit.</summary>
/// <remarks>
/// The node runs the same function for <c>fee</c> with a <c>tx_blob</c> (<c>Fee1.cpp:52</c>) as for a transaction that comes in
/// (<c>applySteps.cpp:165</c>): hooks, parameters, memos, signers and what single types add. <c>TxQ.cpp:2190-2208</c> then
/// raises it to what the open ledger asks. Nothing of that is calculated here.
/// <para>
/// <b>What is still a secret is not asked about.</b> The caller has not decided to send anything yet, and whoever sees the
/// fulfillment of an escrow can finish it. The fee depends on how long such a field is and never on what is in it, so the node
/// gets a stand-in of the same length, see <see cref="Withhold"/>.
/// </para>
/// </remarks>
internal static class FeeEstimate
{
    /// <summary>2 XAH.</summary>
    internal const ulong DefaultLimit = 2_000_000;

    /// <summary><c>computeCreationFee</c>, <c>applyHook.cpp:686</c>.</summary>
    internal const ulong DropsPerByteOfCode = 500;

    // "Signature" is that of a channel claim. The signatures of the transaction have another name and are made up in any case.
    private static readonly string[] Withheld = ["HookParameterValue", "MemoData", "Signature"];

    /// <param name="client">The client.</param>
    /// <param name="transaction">The complete transaction with a <c>Fee</c> of 0, checked and in the spelling that is signed.</param>
    /// <param name="options">How it will be signed, and the limit.</param>
    /// <param name="cancellationToken">Gives the request up.</param>
    /// <returns>The fee in drops.</returns>
    /// <exception cref="FeeLimitExceededException">It is above the limit.</exception>
    /// <exception cref="UnreadableResultException">The answer does not have a fee for this transaction.</exception>
    internal static async Task<ulong> AskAsync(
        IXahauClient client, JsonObject transaction, AutofillOptions options, CancellationToken cancellationToken)
    {
        FeeRequest request = new() { TxBlob = Blob(transaction, options) };
        XahauResponse<FeeResponse> response =
            await client.Request<FeeResponse>(request, cancellationToken).ConfigureAwait(false);

        // Only an answer about a transaction has this member. Without it the other numbers would be those of the cheapest
        // transaction there is, and hooks would be missing in them.
        if (response.Result.HookFeeDrops is null)
            throw Missing(response, "fee", "fee_hooks_feeunits");
        XahauAmount fee = response.Result.Drops?.OpenLedgerFee ?? throw Missing(response, "fee", "drops.open_ledger_fee");
        if (!fee.TryGetDrops(out long drops) || drops < 0)
            throw Missing(response, "fee", "drops.open_ledger_fee");

        ulong required = (ulong)drops;
        ulong limit = Limit(transaction, options);
        return required <= limit ? required : throw new FeeLimitExceededException(required, limit);
    }

    /// <summary>
    /// The bytes that the node calculates with. They have the size of the signed transaction, and nobody can send them: the
    /// signatures consist of the byte FF only. A secp256k1 signature begins with 30, and the last byte of an Ed25519 one is at
    /// most 10, so no key can have made them.
    /// </summary>
    internal static string Blob(JsonObject transaction, AutofillOptions options)
    {
        JsonObject complete = transaction.DeepClone().AsObject();
        Withhold(complete);
        if (options.Signers == 0)
        {
            complete["TxnSignature"] = Signature(CanonicalSignature.MaxLength(options.PublicKey));
        }
        else
        {
            JsonArray signers = new();
            for (int i = 1; i <= options.Signers; i++)
            {
                // Ascending, as the node wants them (STTx.cpp:421-426), and above the two special accounts 0 and 1.
                byte[] account = new byte[20];
                account[0] = 1;
                account[^1] = (byte)i;
                byte[] key = new byte[33];
                key[0] = 2;
                key[^1] = (byte)i;
                signers.Add(new JsonObject
                {
                    ["Signer"] = new JsonObject
                    {
                        ["Account"] = XrplCodec.EncodeAccountID(account),
                        ["SigningPubKey"] = Convert.ToHexString(key),
                        ["TxnSignature"] = Signature(CanonicalSignature.MaxLength(Convert.ToHexString(key))),
                    },
                });
            }
            complete["Signers"] = signers;
        }

        string blob = SigningRules.Encode(() => XahauBinary.Encode(complete));
        SigningRules.RequireSize(blob);
        return blob;
    }

    /// <summary>
    /// Puts something of the same length in the place of what nobody may learn before the transaction is submitted:
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>the fulfillment of an escrow, of which the node charges the length (<c>Escrow.cpp:473</c>) and looks at nothing else for
    /// the fee;</item>
    /// <item>the signature of a channel claim: whoever has it can give it to the destination, which then can take the money. A claim
    /// costs what any transaction costs, and <c>fee</c> does not look at the signature, which is checked in <c>preflight</c> only
    /// (<c>PayChan.cpp:671</c>);</item>
    /// <item>what only a hook or a reader understands, which can be a secret too: the values of parameters, of the transaction
    /// (<c>Transactor.cpp:506</c>) and of the hooks in a <c>SetHook</c> (<c>SetHook.cpp:700</c>), the data of the memos, and the
    /// <c>Blob</c> of an <c>Invoke</c> or a <c>Remit</c> (<c>Invoke.cpp:81</c>, <c>Remit.cpp:633</c>). The node counts their bytes, and
    /// which hooks run does not depend on them.</item>
    /// </list>
    /// The rest is no secret: the proof of an <c>Import</c> is of a public ledger, and the code of a hook, its name and the names of
    /// its parameters are what is asked about.
    /// </remarks>
    private static void Withhold(JsonObject transaction)
    {
        TransactionFields fields = new(transaction, string.Empty);
        if (fields.Has("Fulfillment"))
        {
            (string condition, string fulfillment) =
                PreimageCondition.StandIn(fields.Bytes("Condition"), fields.Bytes("Fulfillment"));
            transaction["Condition"] = condition;
            transaction["Fulfillment"] = fulfillment;
        }

        if (fields.Text("TransactionType") is "Invoke" or "Remit")
            Blank(transaction, "Blob");
        BlankAll(transaction);
    }

    /// <summary>Blanks the fields that are withheld wherever they stand: a parameter can be in a hook that is in a transaction.</summary>
    private static void BlankAll(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (string name in Withheld)
                    Blank(members, name);
                foreach ((string _, JsonNode? member) in members)
                    BlankAll(member);
                break;
            case JsonArray items:
                foreach (JsonNode? item in items)
                    BlankAll(item);
                break;
        }
    }

    private static void Blank(JsonObject holder, string name)
    {
        if (holder[name] is JsonNode value)
            holder[name] = new string('0', value.GetValue<string>().Length);
    }

    internal static ulong Limit(JsonObject transaction, AutofillOptions options)
    {
        if (options.MaxFeeDrops is ulong given)
            return given;

        ulong limit = DefaultLimit;
        if (transaction["Hooks"] is JsonArray hooks)
        {
            // A transaction has at most 1 MiB, so this stays far below the end of the type.
            foreach (JsonNode? hook in hooks)
                limit += DropsPerByteOfCode * (ulong)new TransactionFields(hook!["Hook"]!.AsObject(), "Hooks").Size("CreateCode");
        }
        return limit;
    }

    /// <summary>An answer without something that must not be guessed; a gateway can drop members.</summary>
    internal static UnreadableResultException Missing<T>(XahauResponse<T> response, string command, string member)
        => new(
            command,
            typeof(T),
            response.Raw,
            new JsonException($"The member {member} is missing or has no usable value.", member, null, null));

    private static string Signature(int bytes) => new('F', 2 * bytes);
}
