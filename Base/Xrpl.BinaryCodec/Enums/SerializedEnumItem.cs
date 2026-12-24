using System;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Types;
using Xrpl.BinaryCodec.Util;

namespace Xrpl.BinaryCodec.Enums
{
    public abstract class SerializedEnumItem<TOrd> : EnumItem, ISerializedType
        where TOrd : struct, IConvertible
    {
        protected readonly byte[] Bytes; 
        public void ToBytes(IBytesSink sink)
        {
            // A code below zero has no byte form. The XRP Ledger's entries have always been cut to their low bytes,
            // which turns some results into others, and existing callers keep that.
            if (IsParsed && (Ordinal < 0 || Ordinal >= 1 << (8 * Bytes.Length)))
            {
                throw new BinaryCodecException($"The code {Ordinal} of '{Name}' cannot be written in {Bytes.Length} byte(s).");
            }

            // A copy: every value with this code is this one object, and the sink's owner can change what it got.
            sink.Put((byte[])Bytes?.Clone());
        }

        public JsonNode ToJson()
        {
            return JsonValue.Create(ToString());
        }

        protected SerializedEnumItem(string name, int ordinal) : this(name, ordinal, isParsed: false)
        {
        }

        private protected SerializedEnumItem(string name, int ordinal, bool isParsed) : base(name, ordinal, isParsed)
        {
            var width = Marshal.SizeOf(default(TOrd));
            switch (width)
            {
                case 1:
                    Bytes = new[] { (byte)ordinal };
                    break;
                case 2:
                    Bytes = Bits.GetBytes((ushort) ordinal);
                    break;
            }
        }
    }
}