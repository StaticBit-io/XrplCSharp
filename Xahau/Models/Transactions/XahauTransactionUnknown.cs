using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>
/// A transaction that this version of the library has no class for, or that it could not read. It has the common fields
/// as far as they could be read, and everything it was read from.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="DecodeError"/> is <c>null</c>: only the class is missing, and
/// <see cref="XahauTransactionResponse.Raw"/> has all fields.</item>
/// <item><see cref="DecodeError"/> is there: something in the transaction could not be read. From JSON,
/// <see cref="XahauTransactionResponse.Raw"/> has it as it came; from bytes, <see cref="Blob"/> does.</item>
/// </list>
/// It cannot be signed.
/// </remarks>
public sealed class XahauTransactionUnknown : XahauTransactionResponse
{
    /// <summary>The bytes in hex as they came, when the transaction was binary.</summary>
    [JsonIgnore]
    public string? Blob { get; internal set; }

    /// <summary>Why the transaction could not be read; <c>null</c> when only a class for its type is missing.</summary>
    [JsonIgnore]
    public string? DecodeError { get; internal set; }
}
