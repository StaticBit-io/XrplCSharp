using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Json.Converters;

/// <summary>
/// The base of the converters of the value types. A value refuses a member it does not know, as the codec does,
/// because it cannot keep it and would write something else back. In strict mode the member has already been collected
/// and is passed over.
/// </summary>
internal abstract class ValueConverter<T> : JsonConverter<T>, IStrictShape
    where T : class
{
    protected ValueConverter(bool ignoreUnknown) => IgnoreUnknown = ignoreUnknown;

    private bool IgnoreUnknown { get; }

    /// <summary>The members of the object form.</summary>
    protected abstract string[] Members { get; }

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
    /// end. A member of another name is refused or passed over.
    /// </summary>
    protected string? NextMember(ref Utf8JsonReader reader)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string name = reader.GetString()!;
            reader.Read();
            if (Array.IndexOf(Members, name) >= 0)
                return name;
            if (!IgnoreUnknown)
                throw new JsonException($"{typeof(T).Name} has no member '{name}'.");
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
