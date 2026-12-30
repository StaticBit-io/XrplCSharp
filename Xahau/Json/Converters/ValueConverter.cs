using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Json.Converters;

/// <summary>
/// The base of the converters of the value types. A member that a value does not know is passed over, so that what a
/// later node adds does not make a transaction unreadable; strict mode reports it.
/// </summary>
internal abstract class ValueConverter<T> : JsonConverter<T>, IStrictShape
    where T : class
{
    /// <summary>The members of the object form.</summary>
    protected abstract string[] Members { get; }

    /// <summary>Whether what is written is for the codec or a node; see <see cref="XahauJsonOptions.Outgoing"/>.</summary>
    internal bool IsOutgoing { get; init; }

    /// <summary>A currency code in the form to write.</summary>
    protected string Code(string currency) => IsOutgoing ? LedgerText.ReadableCurrency(currency) : currency;

    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty member in element.EnumerateObject())
        {
            if (Array.IndexOf(Members, member.Name) < 0)
                walker.Unknown(path, member.Name);
        }
    }

    /// <summary>Turns the refusal of a value type into the error of the serializer, which adds the place.</summary>
    protected static TValue Make<TValue>(Func<TValue> make)
    {
        try
        {
            return make();
        }
        catch (ArgumentException error)
        {
            throw new JsonException(error.Message, error);
        }
    }

    /// <summary>
    /// Moves to the next member of the object and returns its name with the reader on its value, or <c>null</c> at the
    /// end. A member of another name is passed over.
    /// </summary>
    protected string? NextMember(ref Utf8JsonReader reader)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string name = reader.GetString()!;
            reader.Read();
            if (Array.IndexOf(Members, name) >= 0)
                return name;
            reader.Skip();
        }
        return null;
    }

    /// <summary>The text of a member, which is there for the first time.</summary>
    protected static string Text(ref Utf8JsonReader reader, string name, string? earlier)
    {
        if (earlier is not null)
            throw new JsonException($"The member '{name}' is there twice.");
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"The member '{name}' must be a string.");
        return reader.GetString()!;
    }
}
