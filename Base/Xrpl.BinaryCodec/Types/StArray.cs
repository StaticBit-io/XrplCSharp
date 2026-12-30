using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/ripple-binary-codec/src/types/st-array.ts

namespace Xrpl.BinaryCodec.Types
{
    /// <summary>
    /// Class for serializing and deserializing Arrays of Objects
    /// </summary>
    public class StArray : List<StObject>, ISerializedType
    {
        /// <summary>
        ///  Construct an STArray from an Array of JSON Objects
        /// </summary>
        /// <param name="collection"> Array of JSON Objects</param>
        public StArray(IEnumerable<StObject> collection) : base(collection)
        {
        }
        /// <summary>
        ///  Construct an STArray 
        /// </summary>
        public StArray()
        {
        }

        /// <inheritdoc />
        public void ToBytes(IBytesSink sink)
        {
            foreach (var so in this)
            {
                so.ToBytes(sink);
            }
        }

        /// <inheritdoc />
        public JsonNode ToJson()
        {
            JsonArray arr = new JsonArray();
            foreach (StObject so in this)
            {
                arr.Add(so.ToJson());
            }
            return arr;
        }
        /// <summary> Deserialize StArray </summary>
        /// <param name="token">json token</param>
        /// <returns></returns>
        [XrplFacade]
        public static StArray FromJson(JsonNode token) => FromJson(token, ProtocolDefinitions.Xrpl, false);

        internal static StArray FromJson(JsonNode token, ProtocolDefinitions definitions, bool strict)
        {
            return StObject.ParseArray(token, definitions, strict, token);
        }
        /// <summary>
        /// Construct a StArray from a BinaryParser
        /// </summary>
        /// <param name="parser">A BinaryParser to read StArray from</param>
        /// <returns></returns>
        public static StArray FromParser(BinaryParser parser, int? hint = null)
        {
            var stArray = new StArray();
            bool ended = false;
            while (!parser.End())
            {
                var field = parser.ReadField();
                if (field.Ordinal == BinarySerializer.ArrayEndMarkerCode)
                {
                    ended = true;
                    break;
                }
                if (parser.RequiresWholeObject && field.Ordinal == BinarySerializer.ObjectEndMarkerCode)
                {
                    throw new BinaryCodecException(
                        $"The end marker of an object is at {parser.Place()}[{stArray.Count}], where an element belongs.");
                }
                var so = new StObject(parser.Definitions);
                var sizeHint = field.IsVlEncoded ? parser.ReadVlLength() : (int?)null;
                // An element is an object one level below its array, as in rippled's STArray
                parser.EnterNested(field, stArray.Count);
                try
                {
                    so.Fields[field] = parser.Definitions.ReadValue(field, parser, null);
                }
                finally
                {
                    parser.ExitNested();
                }
                stArray.Add(so);
            }
            if (parser.RequiresWholeObject && !ended)
            {
                throw new BinaryCodecException($"{parser.Place()} ends without its end marker.");
            }
            return stArray;
        }
    }
}