using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Protocol;

/// <summary>
/// The transaction types of the pinned <c>xahaud</c> release with their fields and flags, as
/// <c>transactions.json</c> records them. Tools/XahauProtocol generates that file from the sources of the release.
/// </summary>
/// <param name="CommonFields">The fields every transaction type has, in the order of <c>TxFormats.cpp</c>.</param>
/// <param name="UniversalFlags">The bits of <c>Flags</c> that mean the same for every type.</param>
/// <param name="Types">Every type of the definitions, ordered by code.</param>
internal sealed record XahauTransactionTable(
    IReadOnlyList<XahauField> CommonFields,
    IReadOnlyDictionary<string, uint> UniversalFlags,
    IReadOnlyList<XahauTransactionFormat> Types)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly Lazy<XahauTransactionTable> LazyCurrent =
        new(() => FromJson(XahauProtocol.ReadResource("Xahau.Protocol.transactions.json")));

    /// <summary>The table embedded in this library.</summary>
    internal static XahauTransactionTable Current => LazyCurrent.Value;

    /// <summary><see cref="Types"/> by the name a transaction has in <c>TransactionType</c>.</summary>
    [JsonIgnore]
    internal IReadOnlyDictionary<string, XahauTransactionFormat> ByName { get; } = Types.ByName(type => type.Name);

    /// <summary>Reads the table. No collection in it can be changed.</summary>
    internal static XahauTransactionTable FromJson(string json)
    {
        XahauTransactionTable read = JsonSerializer.Deserialize<XahauTransactionTable>(json, Options)
            ?? throw new InvalidOperationException("transactions.json is empty.");
        return new XahauTransactionTable(
            read.CommonFields.Frozen(),
            read.UniversalFlags.Frozen(),
            read.Types
                .Select(type => type with
                {
                    Fields = type.Fields.Frozen(),
                    Flags = type.Flags.Frozen(),
                    SetFlagValues = type.SetFlagValues.Frozen(),
                })
                .Frozen());
    }

    internal string ToJson() => JsonSerializer.Serialize(this, Options) + "\n";
}

/// <summary>One transaction type.</summary>
/// <param name="Name">The name, such as <c>Payment</c>.</param>
/// <param name="Code">The value of <c>TransactionType</c> in the binary form.</param>
/// <param name="Category">What the library may do with a transaction of the type.</param>
/// <param name="Amendment">
/// The amendment <c>transactions.macro</c> names for the type, or <see langword="null"/>. A transactor can require
/// further ones in its own code, as <c>AccountDelete</c> does.
/// </param>
/// <param name="Fields">The fields of the type beside <see cref="XahauTransactionTable.CommonFields"/>.</param>
/// <param name="Flags">
/// The bits of <c>Flags</c> the type defines beside the universal ones. Which of them the node accepts can depend on
/// amendments and on the other fields.
/// </param>
/// <param name="SetFlagValues">The values of <c>SetFlag</c> and <c>ClearFlag</c>, which are numbers and no bits.</param>
internal sealed record XahauTransactionFormat(
    string Name,
    int Code,
    XahauCategory Category,
    string? Amendment,
    IReadOnlyList<XahauField> Fields,
    IReadOnlyDictionary<string, uint> Flags,
    IReadOnlyDictionary<string, uint> SetFlagValues);

/// <summary>A field of a transaction type.</summary>
/// <param name="Name">The name of the field in the definitions.</param>
/// <param name="Presence">Whether a transaction has to have it.</param>
/// <param name="Mpt">Whether the source lets the field hold an amount of a multi-purpose token.</param>
internal sealed record XahauField(
    string Name,
    XahauPresence Presence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Mpt = false);

/// <summary>How <c>xahaud</c> requires a field (<c>SOEStyle</c>).</summary>
internal enum XahauPresence
{
    /// <summary><c>soeREQUIRED</c>.</summary>
    Required,

    /// <summary><c>soeOPTIONAL</c>.</summary>
    Optional,

    /// <summary><c>soeDEFAULT</c>: optional, and left out when it holds the default value of its type.</summary>
    Default,
}

/// <summary>What the library may do with a transaction of a type.</summary>
internal enum XahauCategory
{
    /// <summary>A user signs and sends it.</summary>
    Signable,

    /// <summary>Signed elsewhere; the library passes it on and does not sign it.</summary>
    Relayed,

    /// <summary>Only read from a ledger: the node makes it, or refuses it from outside.</summary>
    Readable,

    /// <summary>Its amendment is not enabled. It is read as an unknown transaction.</summary>
    Unknown,
}
