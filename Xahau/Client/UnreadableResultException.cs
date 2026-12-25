using System;
using System.Text.Json;

using Xahau.Json;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>The node carried a request out, and its result cannot be read into the type that was asked for.</summary>
/// <remarks>
/// Do not repeat a request that changes something, such as a <c>submit</c>: it has reached the node. What it answered is
/// in <see cref="Raw"/>. The message holds nothing of the result, but <see cref="Exception.InnerException"/>, and with it
/// <see cref="Exception.ToString"/>, can repeat a value of it.
/// </remarks>
public sealed class UnreadableResultException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="command">The command.</param>
    /// <param name="resultType">The type that was asked for.</param>
    /// <param name="raw">The result; empty when the answer had none.</param>
    /// <param name="innerException">Why it cannot be read.</param>
    public UnreadableResultException(
        string command, Type resultType, XahauRawJson raw, Exception? innerException = null)
        : base(Describe(command, resultType, raw, innerException), innerException)
    {
        Command = command;
        ResultType = resultType;
        Raw = raw;
    }

    /// <summary>The command.</summary>
    public string Command { get; }

    /// <summary>The type that was asked for.</summary>
    public Type ResultType { get; }

    /// <summary>
    /// The result as the node sent it; empty when the answer had none. Nothing in it is masked, and the results of
    /// commands such as <c>wallet_propose</c> hold secrets: do not write it into a log unseen.
    /// </summary>
    public XahauRawJson Raw { get; }

    // The place and not the text of the inner exception, which can repeat a value of the result.
    private static string Describe(string command, Type resultType, XahauRawJson raw, Exception? innerException)
    {
        ArgumentNullException.ThrowIfNull(resultType);
        if (raw.IsEmpty)
            return $"The node carried '{command}' out, but its answer has no result.";

        string place = innerException is JsonException { Path: string path } ? $" at {path}" : string.Empty;
        return $"The node carried '{command}' out, but the result cannot be read as {resultType.Name}{place}.";
    }
}
