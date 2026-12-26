using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Tests.Integration;
using Xahau.Wallet;

using XahauXpopTool;

using Xrpl.Core;

using Xrpl.Keypairs;

namespace Xahau.Tests
{
    /// <summary>Proofs for the unit tests that send an <c>Import</c>: the wallet reads the proof before it signs.</summary>
    internal static class ImportProofs
    {
        /// <summary>
        /// A test key that signs the transactions of the XRP Ledger that a test does not give another signer. It is the
        /// secp256k1 key of the entropy of the wallet tests.
        /// </summary>
        internal static readonly string Seed = XrplKeypairs.GenerateSeed(WalletTransactions.Entropy, "secp256k1");

        private static readonly ConcurrentDictionary<string, string> Blobs = new(StringComparer.Ordinal);

        /// <summary>The master keys of the accounts of the wallet tests, by address.</summary>
        private static readonly Dictionary<string, string> Masters = new[] { "ed25519", "secp256k1" }
            .Select(algorithm => LedgerKey.FromEntropy(WalletTransactions.Entropy, algorithm))
            .ToDictionary(key => key.DerivedAddress, key => key.PublicKey);

        /// <summary>
        /// The <c>Blob</c> for an account: a <c>SetRegularKey</c> of its own, for the main network. The one who signs the
        /// <c>Import</c> has to have signed it, so for an account of the wallet tests it names their master key.
        /// </summary>
        internal static string For(string account) => Blobs.GetOrAdd(account, _ => Hex(Build(
            Masters.TryGetValue(account, out string? key) ? SignedBy(SetRegularKey(account), key) : SetRegularKey(account))));

        /// <summary>A transaction that names a key as its signer. No test here looks at the signature.</summary>
        internal static JsonObject SignedBy(JsonObject transaction, string publicKey)
        {
            transaction["SigningPubKey"] = publicKey;
            transaction["TxnSignature"] = "00";
            return transaction;
        }

        /// <summary>A transaction that names several signers, each by account and key.</summary>
        internal static JsonObject SignedByList(JsonObject transaction, params (string Account, string PublicKey)[] signers)
        {
            transaction["SigningPubKey"] = string.Empty;
            transaction["Signers"] = new JsonArray(signers.Select(signer => (JsonNode)new JsonObject
            {
                ["Signer"] = new JsonObject
                {
                    ["Account"] = signer.Account,
                    ["SigningPubKey"] = signer.PublicKey,
                    ["TxnSignature"] = "00",
                },
            }).ToArray());
            return transaction;
        }

        /// <summary>The same <c>Import</c> with a proof that these wallets, as its signers, can sign.</summary>
        internal static JsonObject ForSigner(JsonObject import, params XahauWallet[] signers)
        {
            JsonObject result = import.DeepClone().AsObject();
            List<(string, string)> list = signers.Select(signer => (signer.Account, signer.PublicKey)).ToList();
            // A proof with one signer is refused.
            if (list.Count == 1)
                list.Add((WalletTransactions.One, WalletTransactions.Key));
            result["Blob"] = Hex(Build(SignedByList(SetRegularKey(import["Account"]!.GetValue<string>()), list.ToArray())));
            return result;
        }

        internal static JsonObject SetRegularKey(string account) => new()
        {
            ["TransactionType"] = "SetRegularKey",
            ["Account"] = account,
            ["RegularKey"] = WalletTransactions.One,
            ["Sequence"] = 7,
            ["Fee"] = "12",
            ["OperationLimit"] = 21337,
        };

        /// <summary>A proof of a transaction, signed with <see cref="Seed"/> if it is not signed yet.</summary>
        internal static JsonObject Build(JsonObject transaction, string result = "tesSUCCESS", DateTimeOffset? expires = null)
            => XpopBuilder.Build(
                transaction.ContainsKey("SigningPubKey") ? transaction : XpopFixtures.Sign(transaction, Seed),
                result,
                expires ?? DateTimeOffset.UtcNow.AddYears(1));

        internal static string Hex(JsonObject proof) => Convert.ToHexString(Encoding.UTF8.GetBytes(proof.ToJsonString()));
    }
}
