using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

using Xahau.Json;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>The node answered a request with an error.</summary>
/// <remarks>
/// Nothing here holds a secret: in the request and in the answer the values of <c>secret</c>, <c>seed</c>,
/// <c>passphrase</c>, the admin credentials and similar members are replaced with <c>&lt;masked&gt;</c>, also where a text such as
/// <see cref="ErrorMessage"/> quotes them as JSON, and so are family seeds and the logins of addresses. Another secret in a member
/// of another name, or in the words of a sentence, is not recognized.
/// </remarks>
public sealed class XahauNodeException : XrplException
{
    /// <summary>Creates the exception from the answer of the node.</summary>
    /// <param name="answer">
    /// The whole answer, an object with <c>error</c> and, if the node gave them, <c>error_code</c>,
    /// <c>error_message</c>, <c>error_exception</c> and <c>request</c>. Secrets in it are masked here.
    /// </param>
    public XahauNodeException(XahauRawJson answer)
        : this(Parts.Read(answer))
    {
    }

    private XahauNodeException(Parts parts)
        : base(parts.Describe())
    {
        Error = parts.Error;
        ErrorCode = parts.ErrorCode;
        ErrorMessage = parts.ErrorMessage;
        ErrorException = parts.ErrorException;
        Command = parts.Command;
        Request = parts.Request;
        Answer = parts.Answer;
    }

    /// <summary>The code of the error, such as <c>actNotFound</c>; the member to decide by.</summary>
    public string? Error { get; }

    /// <summary>The number of the error.</summary>
    public int? ErrorCode { get; }

    /// <summary>What the node says about it, in words.</summary>
    public string? ErrorMessage { get; }

    /// <summary>The text of <c>error_exception</c>, which says what is wrong with a transaction.</summary>
    public string? ErrorException { get; }

    /// <summary>The command that was refused.</summary>
    public string? Command { get; }

    /// <summary>The request as the node repeated it, without secrets; empty when it did not.</summary>
    public XahauRawJson Request { get; }

    /// <summary>The whole answer, without secrets.</summary>
    public XahauRawJson Answer { get; }

    private sealed record Parts(
        string? Error,
        int? ErrorCode,
        string? ErrorMessage,
        string? ErrorException,
        string? Command,
        XahauRawJson Request,
        XahauRawJson Answer)
    {
        // Takes whatever is there: an error must not get lost because one of its members is of another kind.
        internal static Parts Read(XahauRawJson unmasked)
        {
            if (unmasked.IsEmpty)
                return new Parts(null, null, null, null, null, default, default);

            XahauRawJson answer = XahauRawJson.Own(Secrets.Mask(unmasked.Utf8.Span));
            using JsonDocument document = JsonDocument.Parse(answer.Utf8);
            JsonElement root = document.RootElement;
            JsonElement? request = Member(root, "request");
            return new Parts(
                Text(root, "error"),
                Member(root, "error_code") is { ValueKind: JsonValueKind.Number } code && code.TryGetInt32(out int number)
                    ? number
                    : null,
                Text(root, "error_message"),
                Text(root, "error_exception"),
                request is JsonElement sent ? Text(sent, "command") : null,
                request is JsonElement repeated ? XahauRawJson.Own(JsonMarshal.GetRawUtf8Value(repeated).ToArray()) : default,
                answer);
        }

        internal string Describe()
        {
            string refused = Command is null ? "The node reported an error" : $"The node refused '{Command}'";
            string[] details = new[] { ErrorMessage, ErrorException }.OfType<string>().Distinct().ToArray();
            string code = Error ?? "no code";
            return details.Length == 0 ? $"{refused}: {code}" : $"{refused}: {code} - {string.Join(": ", details)}";
        }

        private static JsonElement? Member(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object
                && parent.TryGetProperty(name, out JsonElement value)
                && value.ValueKind != JsonValueKind.Null
                    ? value
                    : null;

        private static string? Text(JsonElement parent, string name)
        {
            if (Member(parent, name) is not JsonElement value)
                return null;

            try
            {
                return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            }
            catch (InvalidOperationException)
            {
                // Half of a surrogate pair cannot be a string.
                return value.GetRawText();
            }
        }
    }
}
