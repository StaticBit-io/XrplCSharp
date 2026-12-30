using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Utils;

using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>
    /// Manifests made with the keys of the library, by the rules of <c>Manifest.cpp</c>. Validators make theirs with
    /// <c>validator-keys</c>, which has no release that a build could download at a pinned place. That the bytes signed here
    /// are the right ones is shown by the signatures of real manifests, which the same rules verify.
    /// </summary>
    internal static class TestManifests
    {
        // "MAN" and a zero byte, HashPrefix.h:82.
        private const string Prefix = "4D414E00";

        internal static LedgerKey Key(string algorithm = "ed25519")
            => LedgerKey.FromEntropy(Guid.NewGuid().ToByteArray(), algorithm);

        /// <summary>The fields of a manifest without its signatures. Without a signing key it is a revocation.</summary>
        internal static JsonObject Fields(LedgerKey master, LedgerKey? signing, uint sequence, string? domain = null)
        {
            JsonObject fields = new() { ["Sequence"] = sequence, ["PublicKey"] = master.PublicKey };
            if (signing is not null)
                fields["SigningPubKey"] = signing.PublicKey;
            if (domain is not null)
                fields["Domain"] = Convert.ToHexString(Encoding.ASCII.GetBytes(domain));
            return fields;
        }

        /// <summary>Adds the signatures of the two keys to the fields.</summary>
        internal static JsonObject Sign(JsonObject fields, LedgerKey master, LedgerKey? signing)
        {
            // Neither signature covers the other one.
            byte[] message = Convert.FromHexString(Prefix + XahauBinary.Encode(fields));
            if (signing is not null)
                fields["Signature"] = Convert.ToHexString(signing.Sign(message));
            fields["MasterSignature"] = Convert.ToHexString(master.Sign(message));
            return fields;
        }

        /// <summary>The object as <c>validator-keys</c> prints a manifest.</summary>
        internal static string Text(JsonObject manifest)
            => Convert.ToBase64String(Convert.FromHexString(XahauBinary.Encode(manifest)));

        internal static string Make(LedgerKey master, LedgerKey? signing, uint sequence = 1, string? domain = null)
            => Text(Sign(Fields(master, signing, sequence, domain), master, signing));
    }
}
