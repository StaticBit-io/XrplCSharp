using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;

using Xahau.Json;

using Xrpl.Core;

namespace Xahau.Client;

/// <summary>A successful answer that nobody has read yet.</summary>
/// <remarks>
/// The receive loop makes it and the caller reads it. So a long result holds up no other answer, and a result that does
/// not fit its type reaches only the caller, not <c>OnError</c> with the text of the whole frame.
/// </remarks>
internal sealed record XahauAnswer(ResponseEnvelope Envelope, byte[] Frame)
{
    /// <exception cref="UnreadableResultException">There is no result, or it is not a <typeparamref name="T"/>.</exception>
    internal XahauResponse<T> Read<T>(string command)
    {
        ReadOnlySpan<byte> result = Frame.AsSpan(Envelope.ResultOffset, Envelope.ResultLength);
        if (result.IsEmpty || result.SequenceEqual("null"u8))
            throw new UnreadableResultException(command, typeof(T), default);

        XahauRawJson raw = XahauRawJson.Own(result.ToArray());
        T? typed;
        try
        {
            typed = raw.Deserialize<T>();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Whatever a converter throws: the request has been carried out, and the caller must not lose its result.
            throw new UnreadableResultException(command, typeof(T), raw, error);
        }

        (bool? validated, uint? ledgerIndex) = ReadLedger(raw.Utf8.Span);
        (string? warning, IReadOnlyList<XahauWarning> warnings) =
            Envelope.HasWarnings ? ReadWarnings(Frame) : (null, Array.Empty<XahauWarning>());

        // Never null: the result is a JSON value other than null.
        return new XahauResponse<T>(typed!)
        {
            Raw = raw,
            Validated = validated,
            LedgerIndex = ledgerIndex,
            Warning = warning,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// Reads <c>warning</c> and <c>warnings</c> of a frame, with their secrets masked: an application writes them into its log.
    /// What has another shape is left out.
    /// </summary>
    internal static (string? Warning, IReadOnlyList<XahauWarning> Warnings) ReadWarnings(byte[] frame)
    {
        string? warning = null;
        List<XahauWarning> warnings = [];

        Utf8JsonReader reader = new(frame);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("warning"u8))
            {
                reader.Read();
                warning = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (reader.ValueTextEquals("warnings"u8))
            {
                reader.Read();
                JsonElement list = JsonElement.ParseValue(ref reader);
                if (list.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement entry in list.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.Object)
                            warnings.Add(ReadWarning(entry));
                    }
                }
            }
            reader.Skip();
        }
        return (warning, warnings);
    }

    private static XahauWarning ReadWarning(JsonElement entry)
    {
        long? id = entry.TryGetProperty("id", out JsonElement number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetInt64(out long value) ? value : null;
        string? message = entry.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()
            : null;
        return new XahauWarning(id, message is null ? null : Secrets.MaskQuoted(message))
        {
            Details = entry.TryGetProperty("details", out JsonElement details)
                ? XahauRawJson.Own(Secrets.Mask(JsonMarshal.GetRawUtf8Value(details)))
                : default,
        };
    }

    private static (bool? Validated, uint? LedgerIndex) ReadLedger(ReadOnlySpan<byte> result)
    {
        bool? validated = null;
        uint? ledgerIndex = null;

        Utf8JsonReader reader = new(result);
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
            return (null, null);

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isValidated = reader.ValueTextEquals("validated"u8);
            bool isIndex = reader.ValueTextEquals("ledger_index"u8);
            reader.Read();
            if (isValidated && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                validated = reader.TokenType == JsonTokenType.True;
            else if (isIndex && reader.TokenType == JsonTokenType.Number && reader.TryGetUInt32(out uint index))
                ledgerIndex = index;
            reader.Skip();
        }
        return (validated, ledgerIndex);
    }
}
