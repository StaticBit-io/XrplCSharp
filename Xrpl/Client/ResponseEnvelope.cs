#nullable enable
using System;
using System.Text.Json;

using Xrpl.Client.Exceptions;

namespace Xrpl.Core;

/// <summary>
/// What the transport has to know about a response to match it with its request. A library that
/// reads envelopes itself fills it with an object initializer.
/// </summary>
public readonly struct ResponseEnvelope
{
    /// <summary>The id; null when it is missing or is not a GUID in a string.</summary>
    public Guid? Id { get; init; }

    /// <summary>The member <c>type</c>.</summary>
    public string? Type { get; init; }

    /// <summary>The member <c>status</c>.</summary>
    public string? Status { get; init; }

    /// <summary>The member <c>error</c>.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// Whether <c>error</c>, <c>error_message</c> or <c>error_exception</c> is there.
    /// </summary>
    public bool HasError { get; init; }

    /// <summary>Whether there is a <c>warning</c>, or at least one entry in <c>warnings</c>.</summary>
    public bool HasWarnings { get; init; }

    /// <summary>Where the member <c>result</c> begins in the frame.</summary>
    public int ResultOffset { get; init; }

    /// <summary>
    /// The length of the member <c>result</c>: 0 when there is none. A JSON null is there, with
    /// length 4.
    /// </summary>
    public int ResultLength { get; init; }

    /// <summary>The library's own envelope, if it made one.</summary>
    public object? Document { get; init; }

    /// <summary>
    /// Reads the envelope of a frame. The members it does not know are skipped, and
    /// <see cref="Document"/> stays null.
    /// </summary>
    /// <exception cref="JsonException">The frame is not a JSON object, or a text member is not text.</exception>
    /// <exception cref="XrplException">The frame is a JSON null.</exception>
    public static ResponseEnvelope Read(byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        Utf8JsonReader reader = new Utf8JsonReader(frame);
        reader.Read();
        if (reader.TokenType == JsonTokenType.Null)
        {
            throw new XrplException("Response frame did not contain a JSON object (received JSON null).");
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException($"Expected an object, got {reader.TokenType}.");
        }

        Guid? id = null;
        string? type = null;
        string? status = null;
        string? error = null;
        bool hasErrorMessage = false;
        bool hasErrorException = false;
        bool hasWarning = false;
        bool hasWarnings = false;
        int resultOffset = 0;
        int resultLength = 0;

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string name = reader.GetString()!;
            reader.Read();
            switch (name)
            {
                case "id":
                    id = reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out Guid parsed) ? parsed : null;
                    reader.Skip();
                    break;
                case "type":
                    type = ReadText(ref reader, name);
                    break;
                case "status":
                    status = ReadText(ref reader, name);
                    break;
                case "error":
                    error = ReadText(ref reader, name);
                    break;
                case "error_message":
                    hasErrorMessage = ReadText(ref reader, name) is not null;
                    break;
                case "error_exception":
                    hasErrorException = ReadText(ref reader, name) is not null;
                    break;
                case "warning":
                    hasWarning = ReadText(ref reader, name) is not null;
                    break;
                case "warnings":
                    hasWarnings = HasElements(ref reader);
                    break;
                case "result":
                    resultOffset = checked((int)reader.TokenStartIndex);
                    reader.Skip();
                    resultLength = checked((int)reader.BytesConsumed) - resultOffset;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        // One more read past the end of the object: it refuses a frame that has anything after it.
        reader.Read();

        return new ResponseEnvelope
        {
            Id = id,
            Type = type,
            Status = status,
            Error = error,
            HasError = error is not null || hasErrorMessage || hasErrorException,
            HasWarnings = hasWarning || hasWarnings,
            ResultOffset = resultOffset,
            ResultLength = resultLength,
        };
    }

    private static string? ReadText(ref Utf8JsonReader reader, string name) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Null => null,
        _ => throw new JsonException($"Expected text in '{name}', got {reader.TokenType}."),
    };

    private static bool HasElements(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return false;
        }

        reader.Read();
        if (reader.TokenType == JsonTokenType.EndArray)
        {
            return false;
        }

        // From inside the array to its end, element by element.
        while (reader.TokenType != JsonTokenType.EndArray)
        {
            reader.Skip();
            reader.Read();
        }

        return true;
    }
}
