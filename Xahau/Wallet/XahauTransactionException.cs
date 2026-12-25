using System;

namespace Xahau.Wallet;

/// <summary>A transaction was refused before a signature was made for it, or signed parts cannot be combined.</summary>
public sealed class XahauTransactionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="path">The field it is about, or null when it is about the transaction as a whole.</param>
    /// <param name="innerException">The cause, or null.</param>
    public XahauTransactionException(string message, string? path = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Path = path;
    }

    /// <summary>
    /// The field the message is about, such as <c>Memos[0].Memo.MemoData</c>; null when it is about the transaction as a
    /// whole.
    /// </summary>
    public string? Path { get; }

    /// <summary>A message that begins with the path.</summary>
    internal static XahauTransactionException At(string path, string problem, Exception? cause = null)
        => new(path.Length == 0 ? problem : $"{path}: {problem}", path.Length == 0 ? null : path, cause);
}
