using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

using System;
using System.Collections.Generic;

using Xrpl.Client.Json;
using Xrpl.Client.Json.Converters;
using Xrpl.Models.Transactions;

//https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/models/methods/baseMethod.ts
//https://xrpl.org/response-formatting.html

namespace Xrpl.Models.Subscriptions
{
    public class BaseResponse
    {
        // Not [JsonIgnore]: System.Text.Json never serializes private fields, so the attribute
        // would be a no-op that misleads a reader into thinking it is load-bearing here.
        // Internal, not private: ErrorResponse adds its own slice-based member (RequestSlice)
        // over the same frame, and needs this to build RawRequest the same way RawResult is built
        // here.
        internal byte[]? _frame;

        private JsonSlice _idSlice;

        private JsonSlice _resultSlice;

        /// <summary>
        /// The recorded bounds, for the envelope of the transport. <see cref="ResultSlice"/> is set-only.
        /// </summary>
        internal JsonSlice ResultBounds => _resultSlice;

        /// <summary>
        /// (WebSocket only) ID provided in the request that prompted this response.
        /// </summary>
        /// <remarks>
        /// Deliberately not the parsed id: binding it to <see cref="object"/> made
        /// System.Text.Json build a <see cref="System.Text.Json.JsonElement"/> whose pooled backing
        /// array is never returned, and it was then formatted back to a string on every response
        /// just to be matched against a pending request's <see cref="System.Guid"/>. Recording
        /// bounds costs nothing, and <see cref="Xrpl.Client.RequestManager"/> parses the Guid straight out of
        /// the bytes.
        /// </remarks>
        [JsonPropertyName("id")]
        [JsonConverter(typeof(JsonSliceConverter))]
        [JsonInclude]
        internal JsonSlice IdSlice
        {
            // Set-only, like the DeliverMax alias on PaymentResponse: System.Text.Json fills it on
            // read but never asks for it on write, so the converter's Write - which refuses, because
            // an envelope rebuilt from bounds would be a different document - is never reached.
            // Without this, serializing any envelope model threw, including the public subscription
            // types a consumer may well log.
            set => _idSlice = value;
        }

        /// <summary>
        /// The <c>id</c> member exactly as the node sent it.
        /// </summary>
        [JsonIgnore]
        public RawJson RawId =>
            _frame is null || _idSlice.IsEmpty
                ? default
                : RawJson.Trusted(_frame, _idSlice.Offset, _idSlice.Length);

        /// <summary>
        /// "error" if the request caused an error
        /// </summary>
        [JsonPropertyName("status")]
        public string Status { get; set; }
        /// <summary>
        /// (WebSocket only) The value response indicates a direct response to an API request.<br/>
        /// Asynchronous notifications use a different value such as ledgerClosed or transaction.
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; }
        /// <summary>
        /// Where the <c>result</c> member sits inside the frame passed to
        /// <see cref="AttachFrame(byte[])"/>.
        /// </summary>
        /// <remarks>
        /// Deliberately not the parsed result: binding it to <see cref="object"/> made
        /// System.Text.Json build a <see cref="System.Text.Json.JsonElement"/> whose pooled backing
        /// array is never returned, and the member was then parsed a second time to reach the
        /// requested type. Recording bounds costs nothing and leaves exactly one parse, cut
        /// straight from the frame.
        /// </remarks>
        [JsonPropertyName("result")]
        [JsonConverter(typeof(JsonSliceConverter))]
        [JsonInclude]
        internal JsonSlice ResultSlice
        {
            set => _resultSlice = value;
        }

        /// <summary>
        /// Pairs this envelope with the frame it was read from.
        /// </summary>
        /// <remarks>
        /// One call instead of a settable property, so the bounds are checked against the buffer
        /// once, where the two meet — a frame that does not match a recorded slice is rejected
        /// here rather than lazily, inside a consumer's read of <see cref="RawResult"/> or
        /// <see cref="RawId"/>. Internal on purpose: the bounds are only meaningful for a reader
        /// that covered one contiguous buffer, which the Stream overloads of System.Text.Json do
        /// not, and keeping this unreachable disarms that path by construction. Virtual so
        /// <see cref="ErrorResponse"/> can check its own <c>RequestSlice</c> the same way before
        /// deferring here.
        /// </remarks>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="frame"/> is <see langword="null"/>.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="frame"/> is too short for a recorded slice.
        /// </exception>
        internal virtual void AttachFrame(byte[] frame)
        {
            if (frame is null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            ValidateSliceFitsFrame(_resultSlice, frame);
            ValidateSliceFitsFrame(_idSlice, frame);

            _frame = frame;
        }

        /// <summary>
        /// Checks that <paramref name="slice"/> lies inside <paramref name="frame"/>. Shared so
        /// every slice-based member — here and in <see cref="ErrorResponse"/> — is checked the
        /// same way, before <see cref="_frame"/> is set for any of them.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="slice"/> does not fit.</exception>
        internal static void ValidateSliceFitsFrame(JsonSlice slice, byte[] frame)
        {
            // Unsigned, matching the check in the RawJson constructor: a negative Offset cast to
            // uint becomes huge and trips the first comparison, instead of making the subtraction
            // below go negative and comparing wrong.
            if (!slice.IsEmpty
                && ((uint)slice.Offset > (uint)frame.Length
                    || (uint)slice.Length > (uint)(frame.Length - slice.Offset)))
            {
                throw new ArgumentException(
                    $"Frame of {frame.Length} bytes does not contain the recorded slice at "
                    + $"[{slice.Offset}, {slice.Offset + (long)slice.Length}).",
                    nameof(frame));
            }
        }

        /// <summary>
        /// The <c>result</c> member exactly as the node sent it.
        /// </summary>
        [JsonIgnore]
        public RawJson RawResult =>
            _frame is null || _resultSlice.IsEmpty
                ? default
                : RawJson.Trusted(_frame, _resultSlice.Offset, _resultSlice.Length);
        /// <summary>
        /// (May be omitted) If this field is provided, the value is the string load.<br/>
        /// This means the client is approaching the rate limiting threshold where the server will disconnect this client.
        /// </summary>
        [JsonPropertyName("warning")]
        public string Warning { get; set; }
        /// <summary>
        /// May be omitted) If this field is provided, it contains one or more Warnings Objects with important warnings.<br/>
        /// For details, see API Warnings (https://xrpl.org/response-formatting.html#api-warnings)
        /// </summary>
        [JsonPropertyName("warnings")]
        public List<RippleResponseWarning>? Warnings { get; set; }
        /// <summary>
        /// (May be omitted) If true, this request and response have been forwarded from a Reporting Mode
        /// server to a P2P Mode server (and back) because the request requires data that is not available in Reporting Mode.<br/>
        /// The default is false.
        /// </summary>
        [JsonPropertyName("forwarded")]
        public bool? Forwarded { get; set; }
        /// <summary>
        /// (May be omitted) The api_version specified in the request, if any.
        /// </summary>
        [JsonPropertyName("api_version")]
        public uint? ApiVersion { get; set; }
    }
    /// <summary>
    /// When the response contains a warnings array, each member of the array represents a separate warning from the server.
    /// </summary>
    public class RippleResponseWarning //todo rename to Waning
    {
        /// <summary>
        /// A unique numeric code for this warning message.
        /// </summary>
        [JsonPropertyName("id")]
        public uint Id { get; set; }
        /// <summary>
        /// A human-readable string describing the cause of this message.<br/>
        /// Do not write software that relies the contents of this message;<br/>
        /// use the id (and details, if applicable) to identify the warning instead.
        /// </summary>
        [JsonPropertyName("message")]
        public string Message { get; set; }
        /// <summary>
        /// (May be omitted) Additional information about this warning.<br/>
        /// The contents vary depending on the type of warning.
        /// </summary>
        /// <remarks>
        /// Values that are not JSON strings are kept as their raw JSON text: warning 1001 (amendment
        /// blocked soon) carries a numeric <c>expected_date</c>, and a string-only binding failed the
        /// whole response, so the request it answered never completed.
        /// </remarks>
        [JsonPropertyName("details")]
        [JsonConverter(typeof(WarningDetailsConverter))]
        public Dictionary<string, string>? Details { get; set; }
    }

    /// <summary>
    /// Reads <see cref="RippleResponseWarning.Details"/>: string values as they are, any other value
    /// as its raw JSON text. Writes a value read as raw JSON back as the same JSON token, so a
    /// numeric <c>expected_date</c> stays a number through a round trip.
    /// </summary>
    internal sealed class WarningDetailsConverter : JsonConverter<Dictionary<string, string>>
    {
        public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException($"Expected an object for warning details, got {reader.TokenType}.");

            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            WarningDetails details = new WarningDetails();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        details[property.Name] = property.Value.GetString();
                        break;
                    case JsonValueKind.Null:
                        details[property.Name] = null;
                        break;
                    default:
                        details.SetRawJson(property.Name, property.Value.GetRawText());
                        break;
                }
            }

            return details;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options)
        {
            WarningDetails read = value as WarningDetails;
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> pair in value)
            {
                if (read != null && read.IsRawJson(pair.Key, pair.Value))
                {
                    writer.WritePropertyName(pair.Key);
                    writer.WriteRawValue(pair.Value);
                }
                else
                {
                    writer.WriteString(pair.Key, pair.Value);
                }
            }
            writer.WriteEndObject();
        }

        /// <summary>
        /// The dictionary <see cref="Read"/> returns, remembering which values were raw JSON.
        /// </summary>
        /// <remarks>
        /// A value counts as raw JSON only while it still holds the text that was read: a caller who
        /// replaces it gets a JSON string back, never unvalidated text written as a raw token.
        /// </remarks>
        private sealed class WarningDetails : Dictionary<string, string>
        {
            private readonly Dictionary<string, string> _rawJson = new Dictionary<string, string>(StringComparer.Ordinal);

            public WarningDetails() : base(StringComparer.Ordinal)
            {
            }

            public void SetRawJson(string key, string rawJson)
            {
                this[key] = rawJson;
                _rawJson[key] = rawJson;
            }

            public bool IsRawJson(string key, string value) =>
                value != null && _rawJson.TryGetValue(key, out string raw) && string.Equals(raw, value, StringComparison.Ordinal);
        }
    }
}
