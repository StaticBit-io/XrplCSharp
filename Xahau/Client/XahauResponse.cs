using System;
using System.Collections.Generic;

using Xahau.Json;

namespace Xahau.Client;

/// <summary>The answer of a node: its result as a type, the bytes of it, and what the node said around it.</summary>
/// <remarks>
/// A member of the answer that <typeparamref name="T"/> does not have is ignored in <see cref="Result"/> and is still in
/// <see cref="Raw"/>. To read nothing but the bytes, use <see cref="XahauRawJson"/> as <typeparamref name="T"/>.
/// </remarks>
/// <typeparam name="T">The type of the result.</typeparam>
public sealed class XahauResponse<T>
{
    /// <summary>Creates a response. The client does it; an application needs it for a test.</summary>
    /// <param name="result">The result.</param>
    public XahauResponse(T result) => Result = result;

    /// <summary>The member <c>result</c> as a <typeparamref name="T"/>.</summary>
    public T Result { get; }

    /// <summary>The member <c>result</c> as the node sent it.</summary>
    public XahauRawJson Raw { get; init; }

    /// <summary>
    /// Whether the data comes from a validated ledger and is final. Null when the answer does not say, which must not be
    /// taken for yes.
    /// </summary>
    public bool? Validated { get; init; }

    /// <summary>
    /// The member <c>ledger_index</c> of the result: the ledger the data comes from, or for a transaction the ledger it is
    /// in. Null when there is none, as in answers from the open ledger.
    /// </summary>
    public uint? LedgerIndex { get; init; }

    /// <summary>
    /// <c>load</c> when the node is about to disconnect this client because of the load it causes; otherwise null.
    /// </summary>
    public string? Warning { get; init; }

    /// <summary>What the node warns about, such as that it is amendment blocked. Empty when there is nothing.</summary>
    public IReadOnlyList<XahauWarning> Warnings { get; init; } = Array.Empty<XahauWarning>();

    /// <summary>Takes the result and its bytes at once.</summary>
    public void Deconstruct(out T result, out XahauRawJson raw)
    {
        result = Result;
        raw = Raw;
    }
}

/// <summary>One entry of the member <c>warnings</c> of an answer. The client masks secrets in it.</summary>
/// <param name="Id">Its number; null when the node gave none.</param>
/// <param name="Message">Its text.</param>
public sealed record XahauWarning(long? Id, string? Message)
{
    /// <summary>The member <c>details</c>, whose content depends on the warning; empty when there is none.</summary>
    public XahauRawJson Details { get; init; }
}
