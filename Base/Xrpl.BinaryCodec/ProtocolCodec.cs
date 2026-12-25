using System;
using System.Collections.Generic;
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
        /// <exception cref="FormatException">The text is not hex, or an account has another length than 0 or 20.</exception>
        /// <exception cref="ArgumentException">The bytes end inside a value.</exception>
        /// <exception cref="InvalidOperationException">The bytes end before an amount, or a length prefix is not valid.</exception>
        /// <exception cref="KeyNotFoundException">The definitions have no field, type or result with a code in the bytes.</exception>
        /// <exception cref="BinaryCodecException">
        /// A field header, an amount or a path is not valid, or objects are nested too deeply. For a network other than the
        /// XRP Ledger also: an end marker is missing or out of place, there are bytes after the end, or a field is there
        /// twice. The message then has the place, such as <c>Memos[0].Memo</c>.
        /// </exception>
        /// <remarks>
        /// The codec of the XRP Ledger reads the bytes named last without an error, as it always has.
        /// </remarks>
        public JsonNode Decode(string hex)
            => Read(hex ?? throw new ArgumentNullException(nameof(hex)));

        /// <summary><see cref="Decode"/> without its check for <c>null</c>.</summary>
        internal JsonNode Read(string hex) => StObject.FromHex(hex, Definitions).ToJson();

        /// <summary>
        /// Writes an object with every serialized field. A member that the definitions do not know is left out, such as
        /// the <c>hash</c> or <c>date</c> a node adds to a transaction.
        /// </summary>
        /// <param name="json">The object.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidJsonException">A value cannot be read.</exception>
        /// <exception cref="KeyNotFoundException">The definitions have no type or result with a name or number given.</exception>
        /// <exception cref="ArgumentException">A hash has the wrong number of bytes.</exception>
        /// <exception cref="InvalidAmountValueException">The value of an issued amount is not a number.</exception>
        /// <exception cref="BinaryCodecException">
        /// An amount is out of range or not whole where it has to be, or a path step or a bridge has an empty account. For a
        /// network other than the XRP Ledger also: a value is read but has no binary form, such as a negative result code.
        /// </exception>
        /// <exception cref="NullReferenceException">A member is <c>null</c>.</exception>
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
        /// <exception cref="KeyNotFoundException">The definitions have no type or result with a name or number given.</exception>
        /// <exception cref="ArgumentException">A hash has the wrong number of bytes.</exception>
        /// <exception cref="InvalidAmountValueException">The value of an issued amount is not a number.</exception>
        /// <exception cref="BinaryCodecException">
        /// An amount is out of range or not whole where it has to be, or a path step or a bridge has an empty account. For a
        /// network other than the XRP Ledger also: a value is read but has no binary form, such as a negative result code.
        /// </exception>
        /// <exception cref="NullReferenceException">A member is <c>null</c>.</exception>
        public string EncodeForSigning(JsonNode json)
            => Serialize(NotNull(json), HashPrefix.TransactionSig.Bytes(), null, signingOnly: true);

        /// <summary>Gives the bytes that one of several signers of a transaction signs.</summary>
        /// <param name="json">The transaction.</param>
        /// <param name="signingAccount">The classic address of the signer.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> or <paramref name="signingAccount"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidJsonException">
        /// A value cannot be read, or a member at any level is not in the definitions.
        /// </exception>
        /// <exception cref="KeyNotFoundException">The definitions have no type or result with a name or number given.</exception>
        /// <exception cref="ArgumentException">A hash has the wrong number of bytes.</exception>
        /// <exception cref="InvalidAmountValueException">The value of an issued amount is not a number.</exception>
        /// <exception cref="BinaryCodecException">
        /// An amount is out of range or not whole where it has to be, or a path step or a bridge has an empty account. For a
        /// network other than the XRP Ledger also: a value is read but has no binary form, such as a negative result code.
        /// </exception>
        /// <exception cref="NullReferenceException">A member is <c>null</c>.</exception>
        /// <exception cref="Xrpl.AddressCodec.EncodingFormatException"><paramref name="signingAccount"/> is not a classic address.</exception>
        public string EncodeForMultiSigning(JsonNode json, string signingAccount)
            => Serialize(
                NotNull(json),
                HashPrefix.TransactionMultiSig.Bytes(),
                new AccountId(signingAccount ?? throw new ArgumentNullException(nameof(signingAccount))).Buffer,
                signingOnly: true);

        /// <summary>
        /// Gives the bytes to sign for a payment channel claim in the native currency. A claim in tokens has another
        /// layout, see <see cref="EncodeForSigningClaim(string, string, string, string)"/>.
        /// </summary>
        /// <param name="channelId">The id of the channel, 64 hex digits.</param>
        /// <param name="drops">The amount in drops.</param>
        /// <returns>The bytes in hex.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="channelId"/> is <c>null</c>.</exception>
        /// <exception cref="FormatException"><paramref name="channelId"/> is not hex.</exception>
        /// <exception cref="ArgumentException"><paramref name="channelId"/> does not have 32 bytes.</exception>
        public string EncodeForSigningClaim(string channelId, ulong drops)
            => ClaimBytes(Hash256.FromHex(channelId ?? throw new ArgumentNullException(nameof(channelId))), drops);

        /// <summary>
        /// Gives the bytes to sign for a claim on a payment channel that holds a token: the prefix, the id of the channel
        /// and the amount as a transaction has it, which is the value in 8 bytes, the currency and the issuer. For a
        /// network with token channels, such as Xahau.
        /// </summary>
        /// <param name="channelId">The id of the channel, 64 hex digits.</param>
        /// <param name="value">The total the claim allows, such as <c>12.5</c>.</param>
        /// <param name="currency">The currency of the channel: three characters or 40 hex digits.</param>
        /// <param name="issuer">The classic address of the issuer.</param>
        /// <returns>The bytes in hex.</returns>
        /// <remarks>
        /// Nothing is compared with a channel: what a signature over the bytes gives away is for the caller to check.
        /// </remarks>
        /// <exception cref="ArgumentNullException">An argument is <c>null</c>.</exception>
        /// <exception cref="NotSupportedException">
        /// The codec is one of the XRP Ledger, where a channel holds XRP only.
        /// </exception>
        /// <exception cref="FormatException"><paramref name="channelId"/> is not hex.</exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="channelId"/> does not have 32 bytes, or the value is negative.
        /// </exception>
        /// <exception cref="InvalidJsonException">The currency or the issuer is one a token cannot have.</exception>
        /// <exception cref="InvalidAmountValueException">The value is not a number.</exception>
        /// <exception cref="BinaryCodecException">The value is out of range.</exception>
        /// <exception cref="Xrpl.AddressCodec.EncodingFormatException"><paramref name="issuer"/> is not an address.</exception>
        public string EncodeForSigningClaim(string channelId, string value, string currency, string issuer)
        {
            // The same bytes would be signed for an amount that the XRP Ledger has no channel for.
            if (string.Equals(Definitions.NativeCurrencyCode, ProtocolDefinitions.XrplNativeCurrencyCode, StringComparison.Ordinal))
            {
                throw new NotSupportedException(
                    $"A payment channel of the XRP Ledger holds {ProtocolDefinitions.XrplNativeCurrencyCode} only, so there is no claim in a token.");
            }

            Hash256 channel = Hash256.FromHex(channelId ?? throw new ArgumentNullException(nameof(channelId)));
            Amount amount = Amount.FromJson(
                new JsonObject
                {
                    ["value"] = value ?? throw new ArgumentNullException(nameof(value)),
                    ["currency"] = currency ?? throw new ArgumentNullException(nameof(currency)),
                    ["issuer"] = issuer ?? throw new ArgumentNullException(nameof(issuer)),
                },
                Definitions);
            // A claim allows a total to be taken. A signature over less than nothing is of no use to anybody who asks for one.
            if (amount.Value is IouValue { IsNegative: true, IsZero: false })
                throw new ArgumentException("The value of a claim is not negative.", nameof(value));

            // PayChan.h of xahaud, serializePayChanAuthorization.
            var list = new BytesList();
            list.Put(HashPrefix.PaymentChannelClaim.Bytes());
            list.Put(channel.Buffer);
            amount.ToBytes(list);
            return B16.Encode(list.ToBytes());
        }

        /// <summary>The preimage of a claim in the native currency, in hex. Every network has the same one.</summary>
        internal static string ClaimBytes(Hash256 channel, ulong drops)
        {
            var list = new BytesList();
            list.Put(HashPrefix.PaymentChannelClaim.Bytes());
            list.Put(channel.Buffer);
            list.Put(Bits.GetBytes(drops));
            return B16.Encode(list.ToBytes());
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

            // BytesHex goes through a public table that any caller can change. The XRP Ledger's side has always used it.
            return Definitions.IsBuiltIn ? list.BytesHex() : B16.Encode(list.ToBytes());
        }
    }
}
