using System;
using System.Collections.Generic;
using System.Diagnostics;
using Xrpl.BinaryCodec.Enums;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/ripple-binary-codec/src/serdes/binary-parser.ts

namespace Xrpl.BinaryCodec.Binary
{
    /// <summary>
    /// BinaryParser is used to compute fields and values from a HexString
    /// </summary>
    public abstract class BinaryParser
    {
        /// <summary> Parser size </summary>
        protected internal int Size;
        /// <summary> cursor position </summary>
        protected internal int Cursor;

        /// <summary>
        /// The deepest a field may sit below the outermost object, as rippled's <c>STVar</c> and
        /// <c>STObject</c> allow: <c>depth &gt; 10</c> throws there.
        /// </summary>
        internal const int MaxNestingDepth = 10;

        private int _depth;

        /// <summary>Creates a parser that reads with the definitions of the XRP Ledger.</summary>
        [XrplFacade]
        protected BinaryParser() : this(ProtocolDefinitions.Xrpl)
        {
        }

        private protected BinaryParser(ProtocolDefinitions definitions)
        {
            Definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        }

        /// <summary>
        /// The network whose bytes these are. Every parser made while reading a value takes the definitions of the
        /// parser it reads from.
        /// </summary>
        internal ProtocolDefinitions Definitions { get; }

        /// <summary>
        /// Enters the level of a field about to be parsed, refusing it past
        /// <see cref="MaxNestingDepth"/>. Pair every call with <see cref="ExitNested"/> in a
        /// <c>finally</c>.
        /// </summary>
        /// <remarks>
        /// Objects and arrays parse recursively, so without the bound a blob of nothing but their
        /// headers recursed until the stack overflowed - which no <c>catch</c> stops, so one
        /// hostile blob ended the process of any service decoding untrusted input. The depth lives
        /// on the parser because every nested reader is handed the same instance.
        /// </remarks>
        /// <exception cref="BinaryCodecException">The field would sit deeper than <see cref="MaxNestingDepth"/>.</exception>
        internal void EnterNested()
        {
            if (_depth >= MaxNestingDepth)
            {
                throw new BinaryCodecException($"Maximum nesting depth of {MaxNestingDepth} exceeded");
            }

            _depth++;
        }

        /// <summary> Leaves the level <see cref="EnterNested"/> entered. </summary>
        internal void ExitNested() => _depth--;
        /// <summary> END of parser </summary>
        /// <returns>bool result</returns>
        public bool End() => Cursor >= Size;
        /// <summary> Cursor position</summary>
        /// <returns>Cursor position</returns>
        public int Pos() => Cursor;
        /// <summary>
        /// Read an integer of given size
        /// </summary>
        /// <returns></returns>
        public int ReadOneInt() => ReadOne() & 0xFF;
        /// <summary> The next byte in the BinaryParser, without consuming it </summary>
        public abstract byte Peek();
        /// <summary> Consume the first n bytes of the BinaryParser </summary>
        /// <param name="n">the number of bytes to skip</param>
        public abstract void Skip(int n);
        /// <summary>  read the byte from the BinaryParser by current cursor position </summary>
        public abstract byte ReadOne();

        public abstract byte ReadUInt8();
        /// <summary>  read the first n bytes from the BinaryParser </summary>
        /// <param name="n">The number of bytes to read</param>
        /// <returns>The bytes</returns>
        public abstract byte[] Read(int n);

        /// <summary>
        ///  Read the field from the BinaryParser
        /// </summary>
        /// <returns>The field represented by the bytes at the head of the BinaryParser</returns>
        /// <exception cref="KeyNotFoundException">The definitions have no field with this code.</exception>
        public Field ReadField()
        {
            int fieldCode = ReadFieldCode();
            if (!Definitions.TryGetField(fieldCode, out Field field))
                throw new KeyNotFoundException($"Couldn't parse field from {fieldCode:x}");

            return field;
        }
        /// <summary>
        /// Reads the field ordinal from the BinaryParser
        /// </summary>
        /// <returns>Field ordinal</returns>
        public int ReadFieldCode()
        {
            var type = ReadUInt8();
            var nth = type & 15;
            type >>= 4;
           
            if (type == 0)
            {
                type = ReadUInt8();
                if (type == 0 || type < 16)
                {
                    throw new BinaryCodecException("Cannot read FieldOrdinal, type_code out of range");
                }
            }

            if (nth == 0)
            {
                nth = ReadUInt8();
                if (nth == 0 || nth < 16)
                {
                    throw new BinaryCodecException("Cannot read FieldOrdinal, type_code out of range");
                }
            }
            return (type << 16) | nth;
        }
        /// <summary>
        /// Reads variable length encoded bytes
        /// </summary>
        /// <returns>The variable length bytes</returns>
        /// <exception cref="InvalidOperationException">Invalid variable length indicator</exception>
        public int ReadVlLength()
        {
            var b1 = ReadUInt8();
            int result;

            switch (b1)
            {
                case <= 192: result = b1;
                    break;
                case <= 240:
                {
                    var b2 = ReadUInt8();
                    result = 193 + (b1 - 193) * 256 + b2;
                    break;
                }
                case <= 254:
                {
                    var b2 = ReadUInt8();
                    var b3 = ReadUInt8();
                    result = 12481 + (b1 - 241) * 65536 + b2 * 256 + b3;
                    break;
                }
                default:
                    throw new InvalidOperationException(
                        "Invalid variable length indicator");
            }

            return result;
        }
        /// <summary> END of parser </summary>
        /// <param name="customEnd">current cursor position</param>
        /// <returns>bool result</returns>
        public bool End(int? customEnd) => Cursor >= Size || Cursor >= customEnd;
    }
}