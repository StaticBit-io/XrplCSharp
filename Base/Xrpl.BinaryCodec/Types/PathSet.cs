using System.Collections.Generic;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;

//https://github.com/XRPLF/xrpl.js/blob/8a9a9bcc28ace65cde46eed5010eb8927374a736/packages/ripple-binary-codec/src/types/path-set.ts
//https://xrpl.org/serialization.html#pathset-fields

namespace Xrpl.BinaryCodec.Types
{
    /// <summary> The object representation of a Hop, an issuer AccountID, an account AccountID, and a Currency or an MPTokenIssuanceID </summary>
    public class PathHop
    {
        #region Constant for masking types of a Hop

        /// <summary> TypeAccount const byte </summary>
        public const byte TypeAccount = 0x01;
        /// <summary> TypeCurrency const byte </summary>
        public const byte TypeCurrency = 0x10;
        /// <summary> type issuer const byte </summary>
        public const byte TypeIssuer = 0x20;
        /// <summary> MPTokenIssuanceID const byte (rippled 3.2.0+, MPTokensV2 amendment) </summary>
        public const byte TypeMpt = 0x40;
        /// <summary> Every bit a hop type byte is allowed to carry </summary>
        public const byte TypeAll = TypeAccount | TypeCurrency | TypeIssuer | TypeMpt;

        #endregion
        /// <summary> account AccountID </summary>
        public readonly AccountId Account;
        /// <summary> issuer AccountID </summary>
        public readonly AccountId Issuer;
        /// <summary> Currency </summary>
        public readonly Currency Currency;
        /// <summary> MPTokenIssuanceID, mutually exclusive with <see cref="Currency"/> </summary>
        public readonly Hash192 MptIssuanceId;
        /// <summary> Hop type byte, synthesized from the fields present </summary>
        public readonly byte Type;
        /// <summary> Create a Hop </summary>
        /// <param name="account">account AccountID</param>
        /// <param name="issuer">issuer AccountID</param>
        /// <param name="currency">Currency</param>
        public PathHop(AccountId account, AccountId issuer, Currency currency)
            : this(account, issuer, currency, null)
        {
        }
        /// <summary> Create a Hop </summary>
        /// <param name="account">account AccountID</param>
        /// <param name="issuer">issuer AccountID</param>
        /// <param name="currency">Currency, mutually exclusive with mptIssuanceId</param>
        /// <param name="mptIssuanceId">MPTokenIssuanceID, mutually exclusive with currency</param>
        public PathHop(AccountId account, AccountId issuer, Currency currency, Hash192 mptIssuanceId)
        {
            if (currency != null && mptIssuanceId != null)
            {
                throw new InvalidJsonException("Path step cannot hold both currency and mpt_issuance_id.");
            }

            AccountId.ThrowIfEmpty(account, "Path step account");
            AccountId.ThrowIfEmpty(issuer, "Path step issuer");

            Account = account;
            Issuer = issuer;
            Currency = currency;
            MptIssuanceId = mptIssuanceId;
            Type = SynthesizeType();
        }
        /// <summary> Deserialize Hot </summary>
        /// <param name="json">json token</param>
        /// <returns></returns>
        /// <summary>
        /// The members a path step may carry.
        /// </summary>
        /// <remarks>
        /// <c>type</c> and <c>type_hex</c> are in the set although nothing here reads them: the
        /// node sends <c>type</c> on every step of a <c>ripple_path_find</c> answer, and this SDK
        /// emits it back out of <see cref="PathHop.ToJson"/>, so a path taken from a response and
        /// put into a payment carries it. The byte is synthesised from which of account, currency
        /// and issuer are present, so the member is redundant rather than unknown - refusing it
        /// would break the ordinary path-finding flow outright. <c>type_hex</c> has not been sent
        /// since rippled 1.7.0 and is tolerated for old data.
        /// </remarks>
        private static readonly HashSet<string> PathStepMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "account", "currency", "issuer", "mpt_issuance_id", "type", "type_hex",
        };

        [XrplFacade]
        public static PathHop FromJson(JsonNode json) => FromJson(json, ProtocolDefinitions.Xrpl);

        internal static PathHop FromJson(JsonNode json, ProtocolDefinitions definitions)
        {
            if (json is JsonObject stepObject)
            {
                foreach (KeyValuePair<string, JsonNode> member in stepObject)
                {
                    if (!PathStepMembers.Contains(member.Key))
                    {
                        throw new InvalidJsonException($"unknown path step property `{member.Key}`");
                    }
                }
            }

            JsonNode mptIssuanceId = json["mpt_issuance_id"];
            if (mptIssuanceId != null
                && (!(mptIssuanceId is JsonValue mptJv) || mptJv.GetValueKind() != JsonValueKind.String))
            {
                throw new InvalidJsonException("Path step property `mpt_issuance_id` must be a JSON string.");
            }

            JsonNode currency = json["currency"];
            // A node leaves an empty member out of a step. Elsewhere an empty currency is the native one, so taking it
            // here would sign another path than the node reads.
            if (!definitions.IsBuiltIn && currency != null && currency.GetValue<string>().Length == 0)
            {
                throw new InvalidJsonException("Path step property `currency` must not be empty.");
            }

            return new PathHop(
                json["account"],
                json["issuer"],
                Currency.FromJson(currency, definitions),
                mptIssuanceId == null ? null : Hash192.FromJson(mptIssuanceId));
        }
        /// <summary> check that hop has issuer AccountID </summary>
        public bool HasIssuer() => Issuer != null;
        /// <summary> check that hop has currency</summary>
        public bool HasCurrency() => Currency != null;
        /// <summary> check that hop has account AccountID </summary>
        public bool HasAccount() => Account != null;
        /// <summary> check that hop has MPTokenIssuanceID </summary>
        public bool HasMpt() => MptIssuanceId != null;
        /// <summary>
        /// generate type for current hop
        /// </summary>
        /// <returns></returns>
        public byte SynthesizeType()
        {
            var type = 0;

            if (HasAccount())
            {
                type |= TypeAccount;
            }
            if (HasCurrency())
            {
                type |= TypeCurrency;
            }
            if (HasIssuer())
            {
                type |= TypeIssuer;
            }
            if (HasMpt())
            {
                type |= TypeMpt;
            }
            return (byte)type;
        }
        /// <summary> Serialize Hop  </summary>
        /// <returns></returns>
        public JsonObject ToJson()
        {
            // int, not byte: a JsonValue<byte> would refuse GetValue<int>() for consumers of Decode
            JsonObject hop = new JsonObject { ["type"] = (int)Type };

            if (HasAccount())
            {
                hop["account"] = JsonValue.Create(Account.ToString());
            }
            if (HasCurrency())
            {
                hop["currency"] = JsonValue.Create(Currency.ToString());
            }
            if (HasMpt())
            {
                hop["mpt_issuance_id"] = JsonValue.Create(MptIssuanceId.ToString());
            }
            if (HasIssuer())
            {
                hop["issuer"] = JsonValue.Create(Issuer.ToString());
            }
            return hop;
        }
    }
    /// <summary> Class for serializing/deserializing Paths </summary>
    public class Path : List<PathHop>
    {
        /// <summary> construct a Path </summary>
        public Path()
        {
        }
        /// <summary>
        /// construct a Path from an Enumerable of Hops
        /// </summary>
        /// <param name="enumerable">Path or array of HopObjects to construct a Path</param>
        public Path(IEnumerable<PathHop> enumerable) : base(enumerable)
        {
        }
        /// <summary> Deserialize Path </summary>
        /// <param name="json">json token</param>
        /// <returns></returns>
        [XrplFacade]
        public static Path FromJson(JsonNode json) => FromJson(json, ProtocolDefinitions.Xrpl);

        internal static Path FromJson(JsonNode json, ProtocolDefinitions definitions)
        {
            Path path = new Path();
            foreach (JsonNode hop in json.AsArray())
            {
                path.Add(PathHop.FromJson(hop, definitions));
            }
            return path;
        }
        /// <summary> Serialize Path  </summary>
        /// <returns></returns>
        public JsonArray ToJson()
        {
            JsonArray array = new JsonArray();
            foreach (PathHop hop in this)
            {
                array.Add(hop.ToJson());
            }
            return array;
        }
    }
    /// <summary> Deserialize and Serialize the PathSet type </summary>
    public class PathSet : List<Path>, ISerializedType
    {

        #region Constants for separating Paths in a PathSet
        /// <summary>
        /// PathSeparator const
        /// </summary>
        public const byte PathSeparatorByte = 0xFF;
        /// <summary>
        /// PathsetEnd const
        /// </summary>
        public const byte PathsetEndByte = 0x00;

        #endregion
        /// <summary> Construct a PathSet </summary>
        private PathSet()
        {
            
        }
        /// <summary>
        /// Construct a PathSet from an Array of Arrays representing paths
        /// </summary>
        /// <param name="collection">A PathSet or Array of Array of HopObjects</param>
        public PathSet(IEnumerable<Path> collection) : base(collection)
        {
        }

        /// <inheritdoc />
        public void ToBytes(IBytesSink buffer)
        {
            var n = 0;
            foreach (var path in this)
            {
                if (path.Count == 0)
                {
                    throw new BinaryCodecException("Empty path in pathset");
                }
                if (n++ != 0)
                {
                    buffer.Put(PathSeparatorByte);
                }
                foreach (var hop in path)
                {
                    // A hop with no field has type 0x00, the set terminator: written out it would end
                    // the set early and the bytes after it would decode as other fields. rippled's
                    // passesLocalChecks refuses such a path (isCanonical) as well.
                    if (hop.Type == PathsetEndByte)
                    {
                        throw new BinaryCodecException("Path element has no account, currency, issuer or mpt_issuance_id");
                    }

                    // Field order mirrors rippled STPathSet::add(): account, MPT, currency, issuer
                    buffer.Put(hop.Type);
                    if (hop.HasAccount())
                    {
                        buffer.Put(hop.Account.BytesForSink());
                    }
                    if (hop.HasMpt())
                    {
                        buffer.Put(hop.MptIssuanceId.Buffer);
                    }
                    if (hop.HasCurrency())
                    {
                        buffer.Put(hop.Currency.BytesForSink());
                    }
                    if (hop.HasIssuer())
                    {
                        buffer.Put(hop.Issuer.BytesForSink());
                    }
                }
            }
            buffer.Put(PathsetEndByte);
        }
        /// <summary>
        /// Get the JSON representation of this PathSet
        /// </summary>
        /// <returns>Array of Array of HopObjects, representing this PathSet</returns>
        public JsonNode ToJson()
        {
            JsonArray array = new JsonArray();
            foreach (Path path in this)
            {
                array.Add(path.ToJson());
            }
            return array;
        }
        /// <summary> Deserialize PathSet </summary>
        /// <param name="token">json token</param>
        /// <returns></returns>
        [XrplFacade]
        public static PathSet FromJson(JsonNode token) => FromJson(token, ProtocolDefinitions.Xrpl);

        internal static PathSet FromJson(JsonNode token, ProtocolDefinitions definitions)
        {
            PathSet pathSet = new PathSet();
            foreach (JsonNode path in token.AsArray())
            {
                pathSet.Add(Path.FromJson(path, definitions));
            }
            return pathSet;
        }
        /// <summary>
        /// Construct a PathSet from a BinaryParser
        /// </summary>
        /// <param name="parser">A BinaryParser to read PathSet from</param>
        /// <param name="hint">unused, kept for the ISerializedType parser signature</param>
        /// <returns></returns>
        public static PathSet FromParser(BinaryParser parser, int? hint=null)
        {
            var pathSet = new PathSet();
            Path path = null;
            bool ended = false;
            while (!parser.End())
            {
                byte rawType = parser.ReadOne();
                if (rawType == PathsetEndByte)
                {
                    // a terminator right after a separator means a trailing empty path
                    if (path == null && pathSet.Count > 0)
                    {
                        throw new BinaryCodecException("Empty path in pathset");
                    }
                    ended = true;
                    break;
                }
                if (path == null)
                {
                    path = new Path();
                    pathSet.Add(path);
                }
                if (rawType == PathSeparatorByte)
                {
                    if (path.Count == 0)
                    {
                        throw new BinaryCodecException("Empty path in pathset");
                    }
                    path = null;
                    continue;
                }
                if ((rawType & ~PathHop.TypeAll) != 0)
                {
                    throw new BinaryCodecException("Bad path element in pathset: unknown type bits");
                }
                if ((rawType & PathHop.TypeCurrency) != 0 && (rawType & PathHop.TypeMpt) != 0)
                {
                    throw new BinaryCodecException("Bad path element in pathset: both currency and MPT");
                }

                AccountId account = null;
                AccountId issuer = null;
                Currency currency = null;
                Hash192 mptIssuanceId = null;

                if ((rawType & PathHop.TypeAccount) != 0)
                {
                    account = AccountId.FromParser(parser);
                }
                if ((rawType & PathHop.TypeMpt) != 0)
                {
                    mptIssuanceId = Hash192.FromParser(parser);
                }
                if ((rawType & PathHop.TypeCurrency) != 0)
                {
                    currency = Currency.FromParser(parser);
                }
                if ((rawType & PathHop.TypeIssuer) != 0)
                {
                    issuer = AccountId.FromParser(parser);
                }
                var hop = new PathHop(account, issuer, currency, mptIssuanceId);
                path.Add(hop);

            }
            if (parser.RequiresWholeObject && !ended)
            {
                throw new BinaryCodecException($"{parser.Place()} ends without its end marker.");
            }
            return pathSet;
        }

    }
}
