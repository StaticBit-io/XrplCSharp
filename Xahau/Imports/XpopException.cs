using System;

using Xrpl.Client.Exceptions;

namespace Xahau.Imports;

/// <summary>A text is no proof (XPOP) that can be read, and where in it the problem is.</summary>
public sealed class XpopException : XrplException
{
    internal XpopException(string place, string problem, Exception? cause = null)
        : base(place.Length == 0 ? problem : $"{place}: {problem}", cause) => Place = place;

    /// <summary>
    /// The member of the proof, such as <c>transaction.blob</c> or <c>validation.unl.blob.expiration</c>; empty when the problem
    /// is the text as a whole.
    /// </summary>
    public string Place { get; }
}
