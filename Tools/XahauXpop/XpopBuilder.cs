using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.Keypairs;

namespace XahauXpopTool;

/// <summary>
/// Makes XPOPs, the proofs that <c>Import</c> carries, for a ledger that never existed. They satisfy a node only if it trusts
/// <see cref="TestKeys.Publisher"/>. The format is what <c>Import.cpp</c> and <c>Import.h</c> of xahaud read.
/// </summary>
internal static class XpopBuilder
{
    /// <summary>"MAN" and a zero byte, xahaud's <c>HashPrefix::manifest</c>. The codec has no use for it.</summary>
    private const uint ManifestPrefix = 0x4D414E00;

    private const uint FullyCanonicalSignature = 0x80000000;
    private const uint FullValidation = 0x00000001;

    private const uint LedgerIndex = 90_000_000;
    private const ulong LedgerDrops = 99_990_000_000_000_000;
    private const byte CloseResolution = 10;

    private static readonly DateTimeOffset NetworkEpoch = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The transaction in the proof is one of the XRP Ledger, and so is everything around it.</summary>
    private static readonly ProtocolCodec Codec = new ProtocolCodec(ProtocolDefinitions.Xrpl);

    /// <summary>Signs a transaction of the XRP Ledger.</summary>
    /// <remarks>
    /// Only for throwaway seeds of the stand. The signature is valid on XRPL mainnet too, and the proof shows the transaction to
    /// everybody.
    /// </remarks>
    /// <param name="transaction">The transaction. It is not changed.</param>
    /// <param name="seed">The seed of the account. The node wants the same key here and on the <c>Import</c>.</param>
    /// <returns>A copy with <c>SigningPubKey</c> and <c>TxnSignature</c>.</returns>
    internal static JsonObject Sign(JsonObject transaction, string seed)
    {
        IXrplKeyPair keys = XrplKeypairs.DeriveKeypair(seed);
        JsonObject signed = transaction.DeepClone().AsObject();
        signed.Remove("TxnSignature");
        signed["SigningPubKey"] = keys.Id();
        signed["TxnSignature"] = XrplKeypairs.Sign(Codec.EncodeForSigning(signed).FromHex(), keys.Pk());
        return signed;
    }

    /// <summary>Makes the proof that a transaction is in a validated ledger.</summary>
    /// <param name="signedTransaction">The transaction with its signature.</param>
    /// <param name="result">Its result, such as <c>tesSUCCESS</c>. The node accepts that one and <c>tec</c> codes.</param>
    /// <param name="listExpires">When the validator list expires. The node compares it with its parent ledger.</param>
    /// <exception cref="ArgumentException">The transaction has no signature.</exception>
    internal static JsonObject Build(JsonObject signedTransaction, string result, DateTimeOffset listExpires)
    {
        if (!signedTransaction.ContainsKey("TxnSignature") && !signedTransaction.ContainsKey("Signers"))
            throw new ArgumentException("The transaction has to be signed.", nameof(signedTransaction));

        byte[] transaction = Codec.Encode(signedTransaction).FromHex();
        byte[] metadata = Codec.Encode(new JsonObject
        {
            ["TransactionIndex"] = 0,
            ["AffectedNodes"] = new JsonArray(),
            ["TransactionResult"] = result,
        }).FromHex();

        byte[][] proof = Proof(transaction, metadata);
        byte[] transactionRoot = Sha512.Half(Utils.Combine(proof), (uint)HashPrefix.InnerNode);

        // Anything will do for what the proof does not cover.
        byte[] parentHash = Sha512.Half(Encoding.ASCII.GetBytes("parent"));
        byte[] stateRoot = Sha512.Half(Encoding.ASCII.GetBytes("state"));
        uint closed = NetworkTime(DateTimeOffset.UtcNow);
        uint parentClosed = closed - CloseResolution;
        byte[] ledgerHash = Sha512.Half(
            Utils.Combine(
                BigEndian(LedgerIndex), BigEndian(LedgerDrops), parentHash, transactionRoot, stateRoot,
                BigEndian(parentClosed), BigEndian(closed), [CloseResolution], [0]),
            (uint)HashPrefix.LedgerHeader);

        return new JsonObject
        {
            ["ledger"] = new JsonObject
            {
                ["index"] = LedgerIndex,
                ["coins"] = LedgerDrops.ToString(),
                ["phash"] = parentHash.ToHex(),
                ["txroot"] = transactionRoot.ToHex(),
                ["acroot"] = stateRoot.ToHex(),
                ["pclose"] = parentClosed,
                ["close"] = closed,
                ["cres"] = CloseResolution,
                ["flags"] = 0,
            },
            ["transaction"] = new JsonObject
            {
                ["blob"] = transaction.ToHex(),
                ["meta"] = metadata.ToHex(),
                ["proof"] = new JsonArray(proof.Select(hash => (JsonNode)hash.ToHex()).ToArray()),
            },
            ["validation"] = new JsonObject
            {
                ["data"] = Validations(ledgerHash, closed),
                ["unl"] = ValidatorList(listExpires),
            },
        };
    }

    /// <summary>The root of a transaction tree with one leaf: sixteen hashes, zero where there is no branch.</summary>
    private static byte[][] Proof(byte[] transaction, byte[] metadata)
    {
        byte[] id = Sha512.Half(transaction, (uint)HashPrefix.TransactionId);
        byte[] leaf = Sha512.Half(
            Utils.Combine(
                BinarySerializer.EncodeVl(transaction.Length), transaction,
                BinarySerializer.EncodeVl(metadata.Length), metadata,
                id),
            (uint)HashPrefix.Transaction);

        byte[][] branches = Enumerable.Range(0, 16).Select(_ => new byte[32]).ToArray();
        branches[id[0] >> 4] = leaf;
        return branches;
    }

    private static JsonObject Validations(byte[] ledgerHash, uint closed)
    {
        JsonObject validations = new JsonObject();
        foreach (ManifestKeys validator in TestKeys.Validators)
        {
            JsonObject validation = new JsonObject
            {
                ["Flags"] = FullyCanonicalSignature | FullValidation,
                ["LedgerHash"] = ledgerHash.ToHex(),
                ["LedgerSequence"] = LedgerIndex,
                ["SigningTime"] = closed,
                ["SigningPubKey"] = validator.Signing.Id(),
            };
            validation["Signature"] = SignObject(validation, (uint)HashPrefix.Validation, validator.Signing);
            validations[XrplCodec.EncodeNodePublic(validator.Signing.Id().FromHex())] = Codec.Encode(validation);
        }
        return validations;
    }

    private static JsonObject ValidatorList(DateTimeOffset expires)
    {
        JsonObject list = new JsonObject
        {
            // The node remembers the highest sequence it has seen of a publisher and refuses lower ones.
            ["sequence"] = 1,
            ["expiration"] = NetworkTime(expires),
            ["validators"] = new JsonArray(TestKeys.Validators.Select(validator => (JsonNode)new JsonObject
            {
                ["validation_public_key"] = validator.Master.Id(),
                ["manifest"] = Manifest(validator),
            }).ToArray()),
        };
        byte[] blob = Encoding.UTF8.GetBytes(list.ToJsonString());

        return new JsonObject
        {
            ["public_key"] = TestKeys.Publisher.Master.Id(),
            ["manifest"] = Manifest(TestKeys.Publisher),
            ["blob"] = Convert.ToBase64String(blob),
            ["signature"] = XrplKeypairs.Sign(blob, TestKeys.Publisher.Signing.Pk()),
            ["version"] = 1,
        };
    }

    /// <summary>The statement, signed with both keys, that the master key stands behind the signing key.</summary>
    private static string Manifest(ManifestKeys keys)
    {
        JsonObject manifest = new JsonObject
        {
            ["Sequence"] = 1,
            ["PublicKey"] = keys.Master.Id(),
            ["SigningPubKey"] = keys.Signing.Id(),
        };
        // Neither signature covers the other one, so both are made before either is added.
        string signature = SignObject(manifest, ManifestPrefix, keys.Signing);
        string masterSignature = SignObject(manifest, ManifestPrefix, keys.Master);
        manifest["Signature"] = signature;
        manifest["MasterSignature"] = masterSignature;
        return Convert.ToBase64String(Codec.Encode(manifest).FromHex());
    }

    private static string SignObject(JsonObject unsigned, uint prefix, IXrplKeyPair keys)
        => XrplKeypairs.Sign(Utils.Combine(BigEndian(prefix), Codec.Encode(unsigned).FromHex()), keys.Pk());

    private static uint NetworkTime(DateTimeOffset time) => checked((uint)(time - NetworkEpoch).TotalSeconds);

    private static byte[] BigEndian(uint value)
    {
        byte[] bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian(ulong value)
    {
        byte[] bytes = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }
}
