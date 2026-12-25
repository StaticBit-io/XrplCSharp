using System;

namespace Xahau.Wallet;

/// <summary>Why a transaction was refused.</summary>
public enum XahauRefusalReason
{
    /// <summary>The transaction does not name its network.</summary>
    MissingNetwork,

    /// <summary>The transaction, or an X-address in it, is for another network than the wallet.</summary>
    OtherNetwork,

    /// <summary>There is no such type of transaction, or nobody can sign and send one of it.</summary>
    TypeCannotBeSent,

    /// <summary>The transaction has a signature already.</summary>
    AlreadySigned,

    /// <summary>The transaction is of an account, or names a key, that this wallet cannot sign it for.</summary>
    OtherSigner,

    /// <summary>A field is unknown, does not belong to the type, is missing, is there twice, or waits for an amendment.</summary>
    Field,

    /// <summary>A value does not have the form that the node takes.</summary>
    Value,

    /// <summary>The fields contradict each other or go beyond a limit.</summary>
    Rule,

    /// <summary>The transaction has more bytes than the node takes.</summary>
    Size,

    /// <summary>A part of a multisignature cannot be combined with the others.</summary>
    Part,
}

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

    /// <summary>The kind of the problem. Only so that the tests compile; the next commit sets it.</summary>
    public XahauRefusalReason Reason => XahauRefusalReason.Value;

    /// <summary>A message that begins with the path.</summary>
    internal static XahauTransactionException At(string path, string problem, Exception? cause = null)
        => new(path.Length == 0 ? problem : $"{path}: {problem}", path.Length == 0 ? null : path, cause);
}
