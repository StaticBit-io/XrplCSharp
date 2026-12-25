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
/// The node runs the same function for <c>fee</c> with a <c>tx_blob</c> (<c>Fee1.cpp:49</c>) as for a transaction that comes in
/// (<c>applySteps.cpp:165</c>): hooks, parameters, memos, signers and what single types add. <c>TxQ.cpp:2199-2210</c> then
/// raises it to what the open ledger asks. Nothing of that is calculated here.
/// </remarks>
internal static class FeeEstimate
{
    /// <summary>2 XAH.</summary>
    internal const ulong DefaultLimit = 2_000_000;

    /// <summary><c>computeCreationFee</c>, <c>applyHook.cpp:686</c>.</summary>
    internal const ulong DropsPerByteOfCode = 500;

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
