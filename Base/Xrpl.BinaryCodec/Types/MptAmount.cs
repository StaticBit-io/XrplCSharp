using System;
using System.Globalization;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Util;

namespace Xrpl.BinaryCodec.Types
{
    public class MptAmount : Amount
    {
        private readonly ProtocolDefinitions _definitions;

        public readonly Hash192 MptIssuanceId;
        public readonly bool IsPositive;
        public readonly ulong MptValue;

        [XrplFacade]
        public MptAmount(string value, string mptIssuanceId)
            : this(value, mptIssuanceId, ProtocolDefinitions.Xrpl)
        {
        }

        internal MptAmount(string value, string mptIssuanceId, ProtocolDefinitions definitions)
            : base(definitions, AmountValue.FromMpt(value))
        {
            _definitions = definitions;
            var parsed = decimal.Parse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            IsPositive = parsed >= 0;
            MptValue = (ulong)Math.Abs(parsed);
            MptIssuanceId = Hash192.FromHex(mptIssuanceId);
        }

        [XrplFacade]
        public MptAmount(bool isPositive, ulong mptValue, Hash192 mptIssuanceId)
            : this(isPositive, mptValue, mptIssuanceId, ProtocolDefinitions.Xrpl)
        {
        }

        internal MptAmount(bool isPositive, ulong mptValue, Hash192 mptIssuanceId, ProtocolDefinitions definitions)
            : base(definitions, AmountValue.FromMpt((isPositive ? "" : "-") + mptValue.ToString(CultureInfo.InvariantCulture)))
        {
            _definitions = definitions;
            IsPositive = isPositive;
            MptValue = mptValue;
            MptIssuanceId = mptIssuanceId;
        }

        /// <inheritdoc />
        public override bool IsNative() => false;

        /// <summary> An amount of the same issuance with another value </summary>
        /// <exception cref="BinaryCodecException">the value is not a whole number or exceeds the MPT maximum</exception>
        public override Amount NewValue(decimal @decimal)
        {
            return new MptAmount(@decimal.ToString(CultureInfo.InvariantCulture), MptIssuanceId.ToString(), _definitions);
        }

        public override void ToBytes(IBytesSink sink)
        {
            byte leadingByte = (byte)(IsPositive ? 0x60 : 0x20);
            sink.Put(new[] { leadingByte });
            
            var amountBytes = Bits.GetBytes(MptValue);
            sink.Put(amountBytes);
            
            MptIssuanceId.ToBytes(sink);
        }

        public override JsonNode ToJson()
        {
            var sign = IsPositive ? "" : "-";
            return new JsonObject
            {
                ["mpt_issuance_id"] = MptIssuanceId.ToString(),
                ["value"] = $"{sign}{MptValue}",
            };
        }

        public static new MptAmount FromParser(BinaryParser parser, int? hint = null)
        {
            var bytes = parser.Read(33);
            return FromBytes(bytes, parser.Definitions);
        }

        [XrplFacade]
        public static MptAmount FromBytes(byte[] bytes) => FromBytes(bytes, ProtocolDefinitions.Xrpl);

        internal static MptAmount FromBytes(byte[] bytes, ProtocolDefinitions definitions)
        {
            if (bytes.Length != 33)
                throw new ArgumentException("MPT Amount must be exactly 33 bytes", nameof(bytes));

            var leadingByte = bytes[0];
            var isPositive = (leadingByte & 0x40) != 0;
            
            var amountBytes = new byte[8];
            Array.Copy(bytes, 1, amountBytes, 0, 8);
            var mptValue = Bits.ToUInt64(amountBytes, 0);
            
            var hash192Bytes = new byte[24];
            Array.Copy(bytes, 9, hash192Bytes, 0, 24);
            var mptIssuanceId = new Hash192(hash192Bytes);
            
            return new MptAmount(isPositive, mptValue, mptIssuanceId, definitions);
        }
    }
}