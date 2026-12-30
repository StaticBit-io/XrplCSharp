using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Keypairs;

namespace Xahau.Client;

/// <summary>Puts the manifest of a validator or publisher on the ledger with a <c>SetManifest</c>.</summary>
/// <remarks>
/// <para>
/// <b>What is passed in</b> is the finished manifest in base64, as the tool that holds the keys of the validator prints it. It is
/// signed by those keys and is public. <b>No secret of a validator ever belongs here</b>: not a key, not a seed, and not the
/// <c>[validator_token]</c> of a server, which holds one. This library has no member that takes them.
/// </para>
/// <para>
/// <b>The transaction has one form</b>, which the node compares byte for byte (<c>SetManifest.cpp:91</c>): the account of the
/// master key, <c>Sequence</c> 0, the <c>NetworkID</c>, the <c>Fee</c>, an empty <c>SigningPubKey</c> and <c>TxnSignature</c>, and
/// the manifest. It has no <c>LastLedgerSequence</c>. So the wallet and autofill do not take it.
/// </para>
/// <para>
/// <b>Whose money it is.</b> The fee is paid by the account of the <b>master key</b>, whoever sends the transaction, and anybody who
/// has the manifest can send it. It is <c>base fee x (100 + 10 x bytes of the manifest)</c>, about 0.025 XAH with a base fee of 10
/// drops, and cannot be chosen. The account has to exist and have that much, or the transaction is in no ledger and costs nothing:
/// <c>terNO_ACCOUNT</c>, <c>terINSUF_FEE_B</c>. Send XAH to it first.
/// </para>
/// <para>
/// <b>One number after the other.</b> The ledger takes a manifest of a master key only with a higher number than the one it has
/// (<c>tefPAST_MANIFEST_SEQ</c>, <c>SetManifest.cpp:268</c>), and a node may have published it already on its own. The number
/// 4294967295 revokes the master key for good: after it nothing of that key is taken (<c>tefREVOKED_MANIFEST</c>).
/// </para>
/// <para>
/// <b>What is checked before anything is sent</b> is what the node checks without a ledger (<c>Manifest.cpp:61</c>): the fields,
/// the keys, the domain, and both signatures, with their canonical form.
/// </para>
/// </remarks>
public static partial class ManifestRelay
{
    // HashPrefix::manifest, HashPrefix.h:82: "MAN" and a zero byte.
    private const string SigningPrefix = "4D414E00";

    // A manifest that the node takes has fewer than 400 bytes. This leaves room for white space and keeps a wrong argument small.
    private const int MaxTextLength = 4096;

    // isLegalAmount: no more drops than there can be.
    private const ulong MaxDrops = 100_000_000_000_000_000;

    private static readonly string[] Allowed =
        ["PublicKey", "MasterSignature", "Sequence", "Domain", "SigningPubKey", "Signature"];

    /// <summary>Makes the one <c>SetManifest</c> that the node takes for a manifest. Nothing is sent and nothing is asked.</summary>
    /// <param name="manifestBase64">
    /// The manifest in base64 with the letters <c>+</c> and <c>/</c> and with its padding. White space between them is passed over.
    /// </param>
    /// <param name="network">The network it is for.</param>
    /// <param name="baseFeeDrops">
    /// The base fee that the network has voted, in drops: <c>drops.base_fee_no_hooks</c> of the method <c>fee</c>. The node takes the
    /// transaction for this very fee only (<c>telMANIFEST_FEE_MISMATCH</c>), and it is taken from the account of the master key.
    /// </param>
    /// <returns>The transaction as bytes and its id. There is no signature of an account in it.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The base fee is 0, or so high that the fee is more than there is XAH.</exception>
    /// <exception cref="XahauTransactionException">
    /// The text is no manifest that the node takes; <see cref="XahauTransactionException.Path"/> names the place, which begins with
    /// <c>Manifest</c>. The text is not in the message.
    /// </exception>
    public static XahauSignature Build(string manifestBase64, XahauNetwork network, ulong baseFeeDrops)
    {
        ArgumentNullException.ThrowIfNull(manifestBase64);
        ArgumentNullException.ThrowIfNull(network);
        JsonObject manifest = Read(manifestBase64);
        return Envelope(manifest, network, Fee(manifest, baseFeeDrops));
    }

    /// <summary>
    /// Sends a manifest and waits until its <c>SetManifest</c> is in a validated ledger. See the remarks of
    /// <see cref="ManifestRelay"/>, which also say who pays.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The base fee is asked from the node, and the fee follows from it.
    /// </para>
    /// <para>
    /// <b>The options.</b> The record and <see cref="XahauSubmitOptions.FailHard"/> are as for any other transaction. The record has no
    /// last ledger. <see cref="XahauSubmitOptions.MaxFeeDrops"/> cannot lower the fee, which is fixed, and is the limit above which
    /// nothing is sent: 2 XAH unless it is set. <see cref="XahauSubmitOptions.LastLedgerDistance"/> has no meaning, because the
    /// transaction cannot have a last ledger, and is refused.
    /// </para>
    /// <para>
    /// <b>There is no "failed" or "expired" without a ledger</b>, because the transaction has no <c>LastLedgerSequence</c>: anybody
    /// can send the same bytes later. A refusal of the node, such as <c>terNO_ACCOUNT</c> or <c>tefPAST_MANIFEST_SEQ</c>, is its
    /// preliminary answer, so the wait goes on until the time is over, and the exception says what the node had answered. A number
    /// that the ledger has passed stays passed; an account that is not there can be funded, and then the transaction can get in.
    /// The same manifest that was published before with the same fee is the same transaction, and the method returns for it.
    /// </para>
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="manifestBase64">The manifest, as for <see cref="Build"/>.</param>
    /// <param name="options">What becomes of its record, and how it is submitted. See the remarks.</param>
    /// <param name="timeout">The longest time for all of it, the step that stores the record included, or <see cref="Timeout.InfiniteTimeSpan"/>.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <returns>The outcome and the transaction as the validated ledger has it.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The time is not above zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> has a <see cref="XahauSubmitOptions.LastLedgerDistance"/>.</exception>
    /// <exception cref="XahauTransactionException">The text is no manifest that the node takes. Nothing was sent.</exception>
    /// <exception cref="FeeLimitExceededException">The fee is above the limit. Nothing was sent.</exception>
    /// <exception cref="XahauNodeException">The node refused a request before it processed it. This call submitted nothing.</exception>
    /// <exception cref="UnreadableResultException">An answer before the submission lacks something. Nothing was submitted.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">The time was over before anything was submitted.</exception>
    /// <exception cref="XahauTransactionFailedException">It is in a validated ledger with a <c>tec</c> result.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// The time was over, the caller cancelled, or reading failed. It may have been applied or can still be, and that is no failure.
    /// <see cref="XahauSubmit.WaitForOutcome"/> takes up the wait. For this transaction it has no end of its own, because there is
    /// no <c>LastLedgerSequence</c>: give it a cancellation token with a limit.
    /// </exception>
    /// <exception cref="OperationCanceledException">Cancelled before anything was submitted.</exception>
    public static Task<XahauTransactionOutcome> SubmitAndWait(
        IXahauClient client, string manifestBase64, XahauSubmitOptions options, TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => SubmitAndWaitAsync(client, manifestBase64, options, timeout, XahauSubmit.PollInterval, cancellationToken);

    internal static async Task<XahauTransactionOutcome> SubmitAndWaitAsync(
        IXahauClient client, string manifestBase64, XahauSubmitOptions options, TimeSpan timeout, TimeSpan interval,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(manifestBase64);
        ArgumentNullException.ThrowIfNull(options);
        if (options.LastLedgerDistance is not null)
        {
            throw new ArgumentException(
                $"A SetManifest cannot have a last ledger, so {nameof(options.LastLedgerDistance)} would do nothing.", nameof(options));
        }
        if (timeout <= TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The time has to be above zero.");
        // Before the first request, so that a wrong text costs nothing.
        JsonObject manifest = Read(manifestBase64);

        using CancellationTokenSource limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(timeout);
        try
        {
            ulong fee = Fee(manifest, await BaseFeeAsync(client, limited.Token).ConfigureAwait(false));
            ulong limit = options.MaxFeeDrops ?? FeeEstimate.DefaultLimit;
            if (fee > limit)
                throw new FeeLimitExceededException(fee, limit);
            XahauSignature transaction = Envelope(manifest, client.Network, fee);
            return await XahauSubmit.SubmitAndWaitWithoutEndAsync(client, transaction.Blob, options, interval, limited.Token)
                .ConfigureAwait(false);
        }
        // When the caller has cancelled, the exception says so already.
        catch (XahauOutcomeUnknownException error) when (error.InnerException is OperationCanceledException
            && limited.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            string answered = error.PreliminaryResult is string result
                ? $" The node had answered {result}. {Explain(result, options.FailHard).Cause} {Explain(result, options.FailHard).Next}".TrimEnd()
                : string.Empty;
            throw new XahauOutcomeUnknownException(
                $"What became of transaction {error.Pending.Hash} is not known. It was not in a validated ledger within "
                + $"{timeout.ToString("c", CultureInfo.InvariantCulture)}.{answered}",
                error.Pending,
                error.PreliminaryResult,
                error.InnerException);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && limited.IsCancellationRequested)
        {
            // The one of the library, not that of System: with it a caller catches all that the network does.
            throw new Xrpl.Client.Exceptions.TimeoutException(
                "The time was over before the manifest was submitted. Nothing was sent.");
        }
    }

    /// <summary>What a preliminary result of a <c>SetManifest</c> says, and what can be done next, in words.</summary>
    internal static (string? Cause, string? Next) Explain(string result, bool failHard)
    {
        const string later = "The same manifest can be sent again.";
        // With fail_hard the node neither keeps nor queues what it did not take with success at once.
        const string dropped = "The node has dropped what it was given and took no fee. A copy that was submitted before can still be "
            + "applied.";
        string left = failHard ? dropped : "The node may also still apply this one.";
        return result switch
        {
            "tesSUCCESS" => (null, null),
            "terNO_ACCOUNT" => (
                "The account of the master key is not in the ledger of the node. It pays the fee.",
                $"Send XAH to it. {later} {left}"),
            "terINSUF_FEE_B" => (
                "The account of the master key does not have the fee.",
                $"Send XAH to it. {later} {left}"),
            "tefPAST_MANIFEST_SEQ" => (
                "The ledger of the node has a manifest of this master key with this number or a higher one. It can be this very one, "
                + "published before with another fee.",
                "Look at the Manifest object of the master key. Only a higher number changes it."),
            "tefREVOKED_MANIFEST" => (
                "The ledger of the node has the revocation of this master key.",
                "No manifest of this key can be published any more."),
            "tefMANIFEST_KEY_IN_USE" => (
                "A key of the manifest is in use already, by another account or by the current manifest of this one.",
                "A clash of the signing key is solved by a manifest with a new one. A clash of the master key, the only key of a "
                + "revocation, is not: the manifest of another account signs with it and has to name another key first."),
            "tefALREADY" => ("The node has this transaction already.", "Find out what became of it."),
            "telINSUF_FEE_P" => (
                "The node asks for more than the fee of a manifest, which cannot be raised: it is loaded, or the hooks that the "
                + "transaction sets off, such as those of the account of the master key, cost more.",
                $"After load has passed, {later.ToLowerInvariant()} Against the cost of hooks that does not help: they have to "
                + "be changed or removed."),
            "telMANIFEST_FEE_MISMATCH" => ("The base fee of the network is another one.", "Ask for it again."),
            _ when result.StartsWith("tec", StringComparison.Ordinal) => (
                null, failHard ? dropped : "The result can still change. If it stays, the fee is taken and nothing else happens."),
            _ => (null, $"That is not final. {later}"),
        };
    }

    /// <summary>
    /// What the node checks of a manifest without a ledger: <c>deserializeManifest</c>, <c>Manifest.cpp:61-170</c>, and
    /// <c>Manifest::verify</c>, <c>:189-208</c>.
    /// </summary>
    /// <param name="manifest">The fields, from <see cref="TransactionInput.Copy"/>.</param>
    /// <exception cref="XahauTransactionException">The node would refuse it.</exception>
    internal static void Verify(JsonObject manifest)
    {
        TransactionFields fields = new(manifest, "Manifest");
        foreach ((string name, _) in manifest)
        {
            // Another field is left over after the template (STObject.cpp:181). Version may not be written with 0
            // (STObject.cpp:160), and no other number is understood (Manifest.cpp:98).
            if (!Allowed.Contains(name, StringComparer.Ordinal))
            {
                throw XahauTransactionException.Field(
                    TransactionInput.Join("Manifest", name), "The node takes no manifest with this field.");
            }
        }
        foreach (string name in new[] { "PublicKey", "MasterSignature", "Sequence" })
            Require(fields, name);
        SigningRules.RequirePublicKey(fields, "PublicKey");

        if (fields.Has("Domain") && !IsDomain(fields.Bytes("Domain")))
        {
            throw fields.Refuse(
                "Domain", "It has to be a domain name of 4 to 128 characters, such as example.com (StringUtilities.cpp:123).");
        }

        bool isRevocation = fields.Number("Sequence") == uint.MaxValue;
        if (isRevocation)
        {
            foreach (string name in new[] { "SigningPubKey", "Signature" })
            {
                if (fields.Has(name))
                    throw fields.Refuse(name, "A revocation, with the number 4294967295, has no signing key and no signature of one.");
            }
        }
        else
        {
            Require(fields, "SigningPubKey");
            Require(fields, "Signature");
            SigningRules.RequirePublicKey(fields, "SigningPubKey");
            if (fields.Text("SigningPubKey") == fields.Text("PublicKey"))
                throw fields.Refuse("SigningPubKey", "The signing key may not be the master key.");
        }

        // Sign.cpp:39-52: the prefix and every field but the two signatures.
        JsonObject signed = manifest.DeepClone().AsObject();
        signed.Remove("Signature");
        signed.Remove("MasterSignature");
        string message = SigningPrefix + XahauBinary.Encode(signed);
        if (!isRevocation)
            RequireSignature(fields, "Signature", "SigningPubKey", message);
        RequireSignature(fields, "MasterSignature", "PublicKey", message);
    }

    private static void Require(TransactionFields fields, string name)
    {
        if (!fields.Has(name))
            throw XahauTransactionException.Field($"Manifest.{name}", "The manifest needs this field.");
    }

    private static void RequireSignature(TransactionFields fields, string signature, string key, string message)
    {
        if (XahauWallet.SignatureProblem(fields.Text(key), message, fields.Bytes(signature)) is string problem)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.Signature, $"Manifest.{signature}", $"The signature {problem}.");
        }
    }

    private static bool IsDomain(byte[] bytes)
        => bytes.Length is >= 4 and <= 128 && Domain().IsMatch(Encoding.Latin1.GetString(bytes));

    [GeneratedRegex(@"\A(?:(?!-)[a-zA-Z0-9-]{1,63}(?<!-)\.)+[A-Za-z]{2,63}\z")]
    private static partial Regex Domain();

    /// <summary>The fields of a manifest, checked with <see cref="Verify"/>.</summary>
    private static JsonObject Read(string manifestBase64)
    {
        if (manifestBase64.Length > MaxTextLength)
            throw NoManifest("The text is too long for a manifest.");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(manifestBase64);
        }
        catch (FormatException)
        {
            throw NoManifest("The text is not base64 with its padding.");
        }
        return Read(bytes);
    }

    /// <summary>The same for the bytes. They are cleared: when it is refused, what was passed can be the secret of a validator.</summary>
    internal static JsonObject Read(byte[] bytes)
    {
        try
        {
            return ReadBytes(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>The errors say nothing of the text: somebody may pass a secret by mistake.</summary>
    private static XahauTransactionException NoManifest(string problem) => XahauTransactionException.Value("Manifest", problem);

    private static JsonObject ReadBytes(byte[] bytes)
    {
        if (bytes.Length > 0 && bytes[0] == (byte)'{')
        {
            throw NoManifest(
                "This is JSON and no manifest. A validator token holds a secret key: pass the manifest only, and keep the token "
                + "where it belongs.");
        }

        // Read into an object and written again, as the node does (Manifest.h:192): the order of the text does not matter.
        JsonObject? read = XahauBinary.Decode(Convert.ToHexString(bytes), out _);
        if (read is null)
            throw NoManifest("The bytes are not an object that this version of the library can read.");
        JsonObject manifest = TransactionInput.Copy(read);
        Verify(manifest);
        return manifest;
    }

    /// <summary><c>canonicalSetManifestFee</c>, <c>SetManifest.cpp:117-148</c>.</summary>
    private static ulong Fee(JsonObject manifest, ulong baseFeeDrops)
    {
        ulong units = 100 + 10 * (ulong)(XahauBinary.Encode(manifest).Length / 2);
        return baseFeeDrops > 0 && baseFeeDrops <= MaxDrops / units
            ? baseFeeDrops * units
            : throw new ArgumentOutOfRangeException(
                nameof(baseFeeDrops), baseFeeDrops, "There is no fee of a manifest for this base fee.");
    }

    /// <summary><c>canonicalSetManifest</c>, <c>SetManifest.cpp:56-75</c>.</summary>
    private static XahauSignature Envelope(JsonObject manifest, XahauNetwork network, ulong fee)
    {
        // Every network of this library has an id above 1024, so each takes the NetworkID (SetManifest.cpp:82).
        JsonObject transaction = new()
        {
            ["TransactionType"] = "SetManifest",
            ["Account"] = XrplKeypairs.DeriveAddress(manifest["PublicKey"]!.GetValue<string>()),
            ["NetworkID"] = (long)network.Id,
            ["Sequence"] = 0L,
            ["Fee"] = fee.ToString(CultureInfo.InvariantCulture),
            ["SigningPubKey"] = string.Empty,
            ["TxnSignature"] = string.Empty,
            ["Manifest"] = manifest.DeepClone(),
        };
        string blob = XahauBinary.Encode(transaction);
        return new XahauSignature(blob, XahauBinary.TransactionHash(blob)!);
    }

    private static async Task<ulong> BaseFeeAsync(IXahauClient client, CancellationToken cancellationToken)
    {
        XahauResponse<FeeResponse> response =
            await client.Request<FeeResponse>(new FeeRequest(), cancellationToken).ConfigureAwait(false);
        // The voted fee of the ledger, without load and without hooks (TxQ.cpp:2198).
        XahauAmount fee = response.Result.Drops?.BaseFeeNoHooks
            ?? throw FeeEstimate.Missing(response, "fee", "drops.base_fee_no_hooks");
        return fee.TryGetDrops(out long drops) && drops > 0
            ? (ulong)drops
            : throw FeeEstimate.Missing(response, "fee", "drops.base_fee_no_hooks");
    }
}
