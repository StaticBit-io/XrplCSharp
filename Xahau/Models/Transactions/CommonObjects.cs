using System;
using System.Text.Json.Serialization;

using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>A note of the sender. All three parts are bytes in hex; by custom they are text.</summary>
public sealed class Memo
{
    /// <summary>What the note is about, in hex.</summary>
    public string? MemoType { get; init; }

    /// <summary>The note, in hex.</summary>
    public string? MemoData { get; init; }

    /// <summary>The format of the note, in hex.</summary>
    public string? MemoFormat { get; init; }

    /// <summary><see cref="MemoType"/> as text; <c>null</c> when it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? TypeText => HexText.Decode(MemoType);

    /// <summary><see cref="MemoData"/> as text; <c>null</c> when it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? DataText => HexText.Decode(MemoData);

    /// <summary><see cref="MemoFormat"/> as text; <c>null</c> when it is not valid UTF-8.</summary>
    [JsonIgnore]
    public string? FormatText => HexText.Decode(MemoFormat);

    /// <summary>A note from texts, which are written in UTF-8.</summary>
    /// <param name="data">The note.</param>
    /// <param name="type">What it is about, or <c>null</c>. The node takes only characters that a URL can have.</param>
    /// <param name="format">Its format, such as <c>text/plain</c>, or <c>null</c>. The same characters.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">A text has half of a surrogate pair.</exception>
    public static Memo FromText(string data, string? type = null, string? format = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Memo
        {
            MemoData = HexText.Encode(data),
            MemoType = type is null ? null : HexText.Encode(type),
            MemoFormat = format is null ? null : HexText.Encode(format),
        };
    }
}

/// <summary>One of several signatures of a transaction.</summary>
public sealed class Signer
{
    /// <summary>Who signed.</summary>
    public string? Account { get; init; }

    /// <summary>The key that signed, in hex.</summary>
    public string? SigningPubKey { get; init; }

    /// <summary>The signature, in hex.</summary>
    public string? TxnSignature { get; init; }
}
