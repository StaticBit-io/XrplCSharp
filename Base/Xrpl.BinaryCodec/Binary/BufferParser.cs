using System;
using Xrpl.BinaryCodec.Util;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/ripple-binary-codec/src/serdes/binary-parser.ts

namespace Xrpl.BinaryCodec.Binary
{
    /// <inheritdoc />
    public class BufferParser : BinaryParser
    {
        /// <summary> buffer bytes </summary>
        protected internal byte[] Bytes;

        /// <summary> Initialize parser from bytes  </summary>
        /// <param name="bytes">bytes</param>
        [XrplFacade]
        public BufferParser (byte[] bytes) : this(bytes, ProtocolDefinitions.Xrpl)
        {
        }

        internal BufferParser(byte[] bytes, ProtocolDefinitions definitions) : base(definitions)
        {
            Size = bytes.Length;
            Bytes = bytes;
        }

        /// <summary>
        /// Initialize bytes to a hex string
        /// </summary>
        /// <param name="hex">hexBytes a hex string</param>
        [XrplFacade]
        public BufferParser(string hex) : this(hex, ProtocolDefinitions.Xrpl)
        {
        }

        internal BufferParser(string hex, ProtocolDefinitions definitions) : this(B16.Decode(hex), definitions)
        {
        }

        /// <inheritdoc />
        public byte[] ToBytes() => Bytes;

        /// <inheritdoc />
        public override byte Peek()
        {
            if (Cursor >= Size)
            {
                throw new InvalidOperationException($"Cannot peek past the end of the parser (position {Cursor}, size {Size})");
            }
            return Bytes[Cursor];
        }

        /// <inheritdoc />
        public override void Skip(int n) => Cursor += n;

        /// <inheritdoc />
        public override byte[] Read(int n)
        {
            byte[] ret = new byte[n];
            Array.Copy(Bytes, Cursor, ret, 0, n);
            Cursor += n;
            return ret;
        }

        public override byte ReadOne() => Bytes[Cursor++];

        /// <summary> Read an n-byte big-endian unsigned integer (n from 0 to 4). </summary>
        public uint ReadUIntN(int n)
        {
            if (n < 0 || n > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(n), "n must be between 0 and 4.");
            }

            var bytes = Read(n);
            uint result = 0;
            for (int i = 0; i < n; i++)
            {
                result = (result << 8) | bytes[i];
            }

            return result;
        }

        public override byte ReadUInt8()
        {
            return (byte)this.ReadUIntN(1);
        }
    }
}