using Xrpl.Client.Exceptions;

namespace Xahau.Wallet;

/// <summary>Why a transaction was refused.</summary>
public enum XahauRefusalReason
{
    /// <summary>The transaction does not name its network.</summary>
    MissingNetwork,

    /// <summary>The transaction, an X-address in it, or the wallet is for another network than it has to be.</summary>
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

    /// <summary>A transaction that is to be sent has no signature, one and several at once, or one that is wrong.</summary>
    Signature,
}

/// <summary>
/// A transaction was refused before a signature was made for it or before it was sent, or signed parts cannot be combined.
/// </summary>
/// <remarks>
/// Neither the message nor <see cref="Path"/> holds a value of the transaction, because somebody may have put a secret into
/// the wrong place. The name of a member that is no field is cut.
/// </remarks>
public sealed class XahauTransactionException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">The kind of the problem.</param>
    /// <param name="message">What is wrong.</param>
    /// <param name="path">The field it is about, or null when it is about the transaction as a whole.</param>
    public XahauTransactionException(XahauRefusalReason reason, string message, string? path = null)
        : base(message)
    {
        Reason = reason;
        Path = path;
    }

    /// <summary>The kind of the problem, for a program to act on.</summary>
    public XahauRefusalReason Reason { get; }

    /// <summary>
    /// The field the message is about, such as <c>Memos[0].Memo.MemoData</c>; null when it is about the transaction as a
    /// whole.
    /// </summary>
    public string? Path { get; }

    /// <summary>A message that begins with the path.</summary>
    internal static XahauTransactionException At(XahauRefusalReason reason, string path, string problem)
        => new(reason, path.Length == 0 ? problem : $"{path}: {problem}", path.Length == 0 ? null : path);

    internal static XahauTransactionException Field(string path, string problem) => At(XahauRefusalReason.Field, path, problem);

    internal static XahauTransactionException Value(string path, string problem) => At(XahauRefusalReason.Value, path, problem);

    internal static XahauTransactionException Rule(string path, string problem) => At(XahauRefusalReason.Rule, path, problem);
}
