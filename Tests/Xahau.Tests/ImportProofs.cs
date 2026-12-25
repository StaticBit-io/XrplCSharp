using System;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Tests.Integration;

using XahauXpopTool;

using Xrpl.Keypairs;

namespace Xahau.Tests
{
    /// <summary>Proofs for the unit tests that send an <c>Import</c>: the wallet reads the proof before it signs.</summary>
    internal static class ImportProofs
    {
        /// <summary>A test key that signs the transaction in the proof; it is the master key of no account here.</summary>
        internal static readonly string Seed = XrplKeypairs.GenerateSeed(WalletTransactions.Entropy, "secp256k1");

        private static readonly ConcurrentDictionary<string, string> Blobs = new(StringComparer.Ordinal);

        /// <summary>The <c>Blob</c> for an account: a <c>SetRegularKey</c> of its own, for the main network.</summary>
        internal static string For(string account)
            => Blobs.GetOrAdd(account, _ => Hex(Build(SetRegularKey(account))));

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
