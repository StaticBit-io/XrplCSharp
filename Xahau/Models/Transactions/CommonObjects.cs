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

/// <summary>A name and a value for a hook, both bytes in hex.</summary>
public sealed class HookParameter
{
    /// <summary>The name, up to 32 bytes.</summary>
    public string? HookParameterName { get; init; }

    /// <summary>The value, up to 256 bytes; <c>null</c> when the parameter is to be removed.</summary>
    public string? HookParameterValue { get; init; }
}
