#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace Xrpl.Core
{
    /// <summary>
    /// What <see cref="KeyDerivation"/> gives: a key pair and the seed it came from. For the client
    /// libraries; an application holds a key as <see cref="LedgerKey"/>.
    /// </summary>
    /// <remarks>
    /// Holds secrets as strings, which cannot be erased. A class and not a record: the
    /// <see cref="ToString"/> of a record prints every property. The secrets are left out of JSON
    /// and of the debugger too, so that only code that asks for them by name gets them.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class DerivedKey
    {
        internal DerivedKey(string publicKey, string privateKey, string? seed, string algorithm)
        {
            PublicKey = publicKey;
            PrivateKey = privateKey;
            Seed = seed;
            Algorithm = algorithm;
        }

        /// <summary>The public key, hex.</summary>
        public string PublicKey { get; }

        /// <summary>The private key, hex. Secret.</summary>
        // IgnoreDataMember is what Newtonsoft.Json reads; it does not know the attribute of System.Text.Json.
        [JsonIgnore]
        [IgnoreDataMember]
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public string PrivateKey { get; }

        /// <summary>The seed the pair was derived from, or null when there is none. Secret.</summary>
        [JsonIgnore]
        [IgnoreDataMember]
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public string? Seed { get; }

        /// <summary>The algorithm of the key: <c>ed25519</c> or <c>secp256k1</c>.</summary>
        public string Algorithm { get; }

        /// <summary>The algorithm and the public key; never a secret.</summary>
        public override string ToString() => $"{Algorithm} {PublicKey}";
    }
}
