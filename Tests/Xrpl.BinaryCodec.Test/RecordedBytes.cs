using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xrpl.BinaryCodec;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// The bytes the codec produces today for every input of <c>Fixtures/RecordedInputs.json</c>,
    /// kept in <c>Fixtures/RecordedBytes.json</c> so that a change of any of them is seen.
    /// </summary>
    internal static class RecordedBytes
    {
        public const string RecordVariable = "RECORD_BYTES";

        private const string SigningAccount = "rJZdUusLDtY9NEsGea7ijqhVrXv98rYBYN";
        private const string InputsFile = "RecordedInputs.json";
        private const string BytesFile = "RecordedBytes.json";

        private static readonly (string Name, Func<JsonNode, string> Run)[] Operations =
        {
            ("Encode", input => XrplBinaryCodec.Encode(input)),
            ("EncodeForSigning", input => XrplBinaryCodec.EncodeForSigning(input)),
            ("EncodeForMultiSigning", input => XrplBinaryCodec.EncodeForMultiSigning(input, SigningAccount)),
            ("Decode", input => XrplBinaryCodec.Decode(XrplBinaryCodec.Encode(input)).ToJsonString()),
            ("EncodeForSigningClaim", input => XrplBinaryCodec.EncodeForSigningClaim(input)),
            ("EncodeForSigningBatch", EncodeForSigningBatch),
        };

        /// <summary>The inputs by name.</summary>
        public static IReadOnlyList<(string Name, JsonObject Json)> Inputs()
        {
            JsonNode file = JsonNode.Parse(File.ReadAllText(OutputPath(InputsFile)))!;
            return file["inputs"]!.AsArray()
                .Select(input => (input!["name"]!.GetValue<string>(), input["json"]!.AsObject()))
                .Append(("code/blob-three-byte-length", BlobWithThreeByteLength()))
                .ToList();
        }

        // The shortest blob whose length takes three bytes; 25 thousand hex characters are not
        // worth keeping in the inputs file.
        private static JsonObject BlobWithThreeByteLength() =>
            new JsonObject { ["MemoData"] = Convert.ToHexString(Enumerable.Range(0, 12481).Select(i => (byte)i).ToArray()) };

        /// <summary>One entry for each pair of input and operation.</summary>
        public static SortedDictionary<string, string> Compute()
        {
            SortedDictionary<string, string> result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach ((string name, JsonObject json) in Inputs())
            {
                foreach ((string operation, Func<JsonNode, string> run) in Operations)
                {
                    string value;
                    try
                    {
                        // A copy, so that no operation can see what another did to the input.
                        value = run(json.DeepClone());
                    }
                    catch (Exception e)
                    {
                        // What the codec refuses is part of its behaviour and must not change either.
                        value = "throws " + e.GetType().Name;
                    }

                    result.Add(name + " | " + operation, value);
                }
            }

            return result;
        }

        public static SortedDictionary<string, string> Load()
        {
            Dictionary<string, string> recorded =
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(OutputPath(BytesFile)))!;
            return new SortedDictionary<string, string>(recorded, StringComparer.Ordinal);
        }

        /// <summary>Writes the file into the source tree, to be committed.</summary>
        public static void Record(SortedDictionary<string, string> bytes, [CallerFilePath] string thisFile = "")
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                WriteIndented = true,
                NewLine = "\n",
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            string path = Path.Combine(Path.GetDirectoryName(thisFile)!, "Fixtures", BytesFile);
            File.WriteAllText(path, JsonSerializer.Serialize(bytes, options) + "\n", new UTF8Encoding(false));
        }

        private static string OutputPath(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", file);

        // Only the inputs made for this operation carry these members; for the others the recorded
        // result is the refusal.
        private static string EncodeForSigningBatch(JsonNode input)
        {
            string account = input["account"]?.GetValue<string>();
            uint sequence = input["sequence"]?.GetValue<uint>() ?? 0;
            uint flags = input["flags"]?.GetValue<uint>() ?? 0;
            IEnumerable<string> txIds = input["txIDs"]?.AsArray().Select(id => id!.GetValue<string>()).ToList();
            return Convert.ToHexString(XrplBinaryCodec.EncodeForSigningBatch(account, sequence, flags, txIds));
        }
    }
}
