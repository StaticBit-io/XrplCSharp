using System;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.BinaryCodec.Types;
using Xrpl.BinaryCodec.Util;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// Reads and writes the binary format of one network. The same number is another transaction type, field or currency on
    /// another network, so a codec is made for the definitions of one and is used for that one only.
    /// </summary>
    /// <remarks>
    /// An instance keeps no state between calls and can be used by several threads at once.
    /// <see cref="XrplBinaryCodec"/> is the same codec over <see cref="ProtocolDefinitions.Xrpl"/>, with the preimages
    /// that only the XRP Ledger has.
    /// </remarks>
    public sealed class ProtocolCodec
    {
        /// <summary>Creates a codec for one network.</summary>
        /// <param name="definitions">The fields, types and native currency of the network.</param>
        /// <exception cref="ArgumentNullException"><paramref name="definitions"/> is <c>null</c>.</exception>
        public ProtocolCodec(ProtocolDefinitions definitions)
        {
            Definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        }

        /// <summary>The network this codec is for.</summary>
        public ProtocolDefinitions Definitions { get; }

        /// <summary>Reads a serialized transaction, ledger object or metadata.</summary>
        /// <param name="hex">The bytes in hex.</param>
        /// <returns>The object as JSON, with the names of this network.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="hex"/> is <c>null</c>.</exception>
        public JsonNode Decode(string hex)
            => StObject.FromHex(hex ?? throw new ArgumentNullException(nameof(hex)), Definitions).ToJson();

        /// <summary>
        /// Writes an object with every serialized field. A member that the definitions do not know is left out, such as
        /// the <c>hash</c> or <c>date</c> a node adds to a transaction.
        /// </summary>
        /// <param name="json">The object.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidJsonException">A value cannot be read.</exception>
        public string Encode(JsonNode json) => Serialize(NotNull(json), null, null, signingOnly: false);

        /// <summary>
        /// Gives the bytes that the only signer of a transaction signs: the signing prefix and the signing fields.
        /// </summary>
        /// <param name="json">The transaction.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidJsonException">
        /// A value cannot be read, or a member at any level is not in the definitions.
        /// </exception>
        public string EncodeForSigning(JsonNode json)
            => Serialize(NotNull(json), HashPrefix.TransactionSig.Bytes(), null, signingOnly: true);

        /// <summary>Gives the bytes that one of several signers of a transaction signs.</summary>
        /// <param name="json">The transaction.</param>
        /// <param name="signingAccount">The classic address of the signer.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidJsonException">
        /// A value cannot be read, or a member at any level is not in the definitions.
        /// </exception>
        public string EncodeForMultiSigning(JsonNode json, string signingAccount)
            => Serialize(
                NotNull(json),
                HashPrefix.TransactionMultiSig.Bytes(),
                new AccountId(signingAccount).Buffer,
                signingOnly: true);

        /// <summary>
        /// Gives the bytes to sign for a payment channel claim in the native currency. A claim in tokens has another
        /// layout and cannot be made here.
        /// </summary>
        /// <param name="channelId">The id of the channel, 64 hex digits.</param>
        /// <param name="drops">The amount in drops.</param>
        /// <returns>The bytes in hex.</returns>
        public string EncodeForSigningClaim(string channelId, ulong drops)
        {
            var list = new BytesList();
            list.Put(HashPrefix.PaymentChannelClaim.Bytes());
            list.Put(Hash256.FromHex(channelId).Buffer);
            list.Put(Bits.GetBytes(drops));
            return list.BytesHex();
        }

        private static JsonNode NotNull(JsonNode json) => json ?? throw new ArgumentNullException(nameof(json));

        /// <summary>Writes an object between two runs of bytes.</summary>
        /// <param name="json">The object.</param>
        /// <param name="prefix">The bytes before it, or <c>null</c>.</param>
        /// <param name="suffix">The bytes after it, or <c>null</c>.</param>
        /// <param name="signingOnly">
        /// Whether to write the signing fields only and refuse, at every level, a member that the definitions do not know.
        /// </param>
        internal string Serialize(JsonNode json, byte[] prefix, byte[] suffix, bool signingOnly)
        {
            var list = new BytesList();
            if (prefix != null)
            {
                list.Put(prefix);
            }

            StObject so = StObject.FromJson(json, Definitions, strict: signingOnly);
            if (signingOnly)
            {
                so.FilterIsSigning();
            }
            list.Put(so.ToBytes());

            if (suffix != null)
            {
                list.Put(suffix);
            }
            return list.BytesHex();
        }
    }
}
