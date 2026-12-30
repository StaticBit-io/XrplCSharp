using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;

namespace Xahau.Wallet;

/// <summary>
/// Copies what a caller gives as a transaction into JSON of its own, which holds only texts, whole numbers, objects and
/// arrays.
/// </summary>
/// <remarks>
/// <para>
/// The copy is what is checked and signed, so a caller that changes his object after it was made changes nothing. The copy
/// also takes away the ways in which one value can be read in two: a member that is there twice, a number such as
/// <c>21337.0</c>, a <see cref="double"/>, whose text is not always the number that was meant, and a
/// <see cref="JsonValue"/> that shows another value than it holds.
/// </para>
/// <para>
/// Taken are: <see cref="JsonNode"/> and <see cref="JsonElement"/>; dictionaries with text keys; lists; texts; the integer
/// types up to 64 bits; <see cref="XahauTransactionType"/>; <see cref="XahauAmount"/>, <see cref="XahauIssue"/> and
/// <see cref="XahauPathStep"/>. Everything else is refused, a <see cref="decimal"/> and an array of bytes too.
/// </para>
/// </remarks>
internal static partial class TransactionInput
{
    /// <summary>
    /// The node takes objects ten levels deep (<c>STObject.cpp:59</c>), and no type of transaction comes near. The limit
    /// is here so that a dictionary that contains itself is an error and not the end of the process.
    /// </summary>
    private const int MaxDepth = 24;

    /// <summary>
    /// How much of a name is shown that is no field: enough to find a misspelled one, and about half of a seed that
    /// somebody used as a name.
    /// </summary>
    private const int MaxUnknownName = 16;

    [GeneratedRegex(@"\A(0|-?[1-9][0-9]*)\z")]
    private static partial Regex WholeNumber();

    /// <summary>Reads everything of the caller's object once.</summary>
    /// <exception cref="XahauTransactionException">Something in it is not taken. The exception has the path.</exception>
    internal static JsonObject Copy(object transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return Value(transaction, string.Empty, 0) as JsonObject
            ?? throw XahauTransactionException.Value(string.Empty, "A transaction is an object with named members.");
    }

    /// <summary>
    /// A copy as nested dictionaries and lists of plain values, for a caller who gave a dictionary. Nothing in it belongs to
    /// anybody else.
    /// </summary>
    /// <param name="copy">The transaction, from <see cref="Copy"/>.</param>
    internal static Dictionary<string, object> Plain(JsonObject copy)
    {
        Dictionary<string, object> result = new(StringComparer.Ordinal);
        foreach ((string name, JsonNode? value) in copy)
            result[name] = PlainValue(value!);
        return result;
    }

    private static object PlainValue(JsonNode value) => value switch
    {
        JsonObject members => Plain(members),
        JsonArray items => items.Select(item => PlainValue(item!)).ToList(),
        // These are all that Copy makes.
        JsonValue scalar when scalar.TryGetValue(out string? text) => text,
        JsonValue scalar when scalar.TryGetValue(out bool flag) => flag,
        JsonValue scalar when scalar.TryGetValue(out long number) => number,
        _ => value.GetValue<ulong>(),
    };

    /// <summary>The path of a member. A name that no field has is cut, see <see cref="MaxUnknownName"/>.</summary>
    internal static string Join(string path, string name)
    {
        if (!XahauProtocol.Definitions.TryGetField(name, out _))
        {
            string shown = string.Concat(name.Take(MaxUnknownName).Select(c => c is > ' ' and < '\x7F' ? c : '?'));
            name = name.Length > MaxUnknownName ? shown + "..." : shown;
        }
        return path.Length == 0 ? name : $"{path}.{name}";
    }

    private static JsonNode Value(object? value, string path, int depth)
    {
        if (depth > MaxDepth)
            throw XahauTransactionException.Value(path, "The transaction is nested too deeply.");

        switch (value)
        {
            case null:
                throw XahauTransactionException.Value(path, "The value is null. Leave the member out instead.");
            case JsonNode node:
                return Node(node, path, depth);
            case JsonElement element:
                return Element(element, path, depth);
            case string text:
                return JsonValue.Create(WellFormed(text, path))!;
            case bool flag:
                return JsonValue.Create(flag);
            case XahauTransactionType type:
                return Enum.IsDefined(type) && type != XahauTransactionType.Unknown
                    ? JsonValue.Create(type.ToString())!
                    : throw XahauTransactionException.At(
                        XahauRefusalReason.TypeCannotBeSent, path, "This is not a type of transaction.");
            case sbyte or byte or short or ushort or int or uint or long:
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            case ulong number:
                return Number(number);
            case float or double or Half:
                throw XahauTransactionException.Value(
                    path,
                    $"A {value.GetType().Name} is not taken, because it may not be the number that was meant. Give an "
                    + "amount as text, and any other number as an integer.");
            case decimal:
                throw XahauTransactionException.Value(
                    path, "A Decimal is not taken. Give an amount as text, and any other number as an integer.");
            case byte[]:
                throw XahauTransactionException.Value(path, "Bytes are given as text in hex.");
            case XahauAmount or XahauIssue or XahauPathStep:
                return Element(
                    JsonSerializer.SerializeToElement(value, value.GetType(), XahauJsonOptions.Outgoing), path, depth);
            case IDictionary dictionary:
                return Members(Entries(dictionary, path), path, depth);
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                return Members(pairs, path, depth);
            case IEnumerable items:
                return Items(items, path, depth);
            default:
                throw XahauTransactionException.Value(path, $"A value of the type {value.GetType().Name} is not taken.");
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> Entries(IDictionary dictionary, string path)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is not string name)
                throw XahauTransactionException.Value(path, "The keys of a dictionary have to be texts.");
            yield return KeyValuePair.Create(name, entry.Value);
        }
    }

    private static JsonObject Members(IEnumerable<KeyValuePair<string, object?>> members, string path, int depth)
    {
        JsonObject copy = new();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, object? value) in members)
        {
            string place = Join(path, name);
            if (copy.ContainsKey(name))
                throw XahauTransactionException.Field(place, "The member is there twice.");
            if (!names.Add(name))
                throw XahauTransactionException.Field(place, "Another member has the same name in another case.");
            copy[name] = Value(value, place, depth + 1);
        }
        return copy;
    }

    private static JsonArray Items(IEnumerable items, string path, int depth)
    {
        JsonArray copy = new();
        foreach (object? item in items)
            copy.Add(Value(item, $"{path}[{copy.Count}]", depth + 1));
        return copy;
    }

    /// <summary>
    /// Takes the text of a node, once, and reads that: it is what the caller sees. The text of a <see cref="JsonValue"/> can
    /// come from a converter, so it is compared with the value inside.
    /// </summary>
    private static JsonNode Node(JsonNode node, string path, int depth)
    {
        JsonNode copy;
        try
        {
            using JsonDocument document = JsonDocument.Parse(node.ToJsonString());
            copy = Element(document.RootElement, path, depth);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Without the cause, whose text may have a value.
            throw XahauTransactionException.Value(
                Unwritable(node, path, depth), "The JSON cannot be written as text and read again.");
        }

        try
        {
            RequireShown(node, copy, path, depth);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            throw Changed(path);
        }
        return copy;
    }

    /// <summary>The deepest place in a node that cannot be written, for the message only.</summary>
    private static string Unwritable(JsonNode node, string path, int depth)
    {
        if (depth > MaxDepth)
            return path;
        try
        {
            IEnumerable<(string Path, JsonNode? Node)> children = node switch
            {
                JsonObject members => members.Select(member => (Join(path, member.Key), member.Value)),
                JsonArray items => items.Select((item, i) => ($"{path}[{i}]", item)),
                _ => [],
            };
            foreach ((string place, JsonNode? child) in children)
            {
                if (child is not null && !CanBeWritten(child))
                    return Unwritable(child, place, depth + 1);
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // The names themselves cannot be read, so this is the place.
        }
        return path;
    }

    private static bool CanBeWritten(JsonNode node)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(node.ToJsonString());
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static void RequireShown(JsonNode node, JsonNode copy, string path, int depth)
    {
        switch (node)
        {
            case JsonObject members:
                if (copy is not JsonObject copied || copied.Count != members.Count)
                    throw Changed(path);
                foreach ((string name, JsonNode? member) in members)
                {
                    string place = Join(path, name);
                    if (member is null || copied[name] is not JsonNode shown)
                        throw Changed(place);
                    RequireShown(member, shown, place, depth + 1);
                }
                break;
            case JsonArray items:
                if (copy is not JsonArray list || list.Count != items.Count)
                    throw Changed(path);
                for (int i = 0; i < items.Count; i++)
                    RequireShown(items[i] ?? throw Changed(path), list[i]!, $"{path}[{i}]", depth + 1);
                break;
            default:
                // A value from parsed text is an element, and its text is all there is of it.
                if (node.AsValue().TryGetValue(out object? held) && held is not null and not JsonElement
                    && !IsNumberOf(held, copy)
                    && !JsonNode.DeepEquals(Value(held, path, depth), copy))
                {
                    throw XahauTransactionException.Value(path, "The value shows something else in JSON than it holds.");
                }
                break;
        }
    }

    /// <summary>
    /// Whether the JSON is the number of the type that is held: without a converter an enum is written as its number. Its
    /// name is what <see cref="Value"/> gives and needs no case of its own.
    /// </summary>
    private static bool IsNumberOf(object held, JsonNode copy)
        => held is XahauTransactionType type && copy is JsonValue shown
            && shown.TryGetValue(out long number) && number == (long)type;

    private static XahauTransactionException Changed(string path)
        => XahauTransactionException.Value(path, "The JSON changed while it was read.");

    private static JsonNode Element(JsonElement element, string path, int depth)
    {
        if (depth > MaxDepth)
            throw XahauTransactionException.Value(path, "The transaction is nested too deeply.");

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return Members(ElementMembers(element, path), path, depth);
            case JsonValueKind.Array:
                return Items(element.EnumerateArray(), path, depth);
            case JsonValueKind.String:
                return JsonValue.Create(Text(() => element.GetString()!, path))!;
            case JsonValueKind.True or JsonValueKind.False:
                return JsonValue.Create(element.GetBoolean());
            case JsonValueKind.Number:
                // The node reads 21337.0 and 2e4 as fractions and refuses them.
                if (WholeNumber().IsMatch(element.GetRawText()))
                {
                    if (element.TryGetInt64(out long number))
                        return JsonValue.Create(number);
                    if (element.TryGetUInt64(out ulong large))
                        return JsonValue.Create(large);
                }
                throw XahauTransactionException.Value(
                    path, "The number is not a whole one, written in plain digits, that fits into 64 bits.");
            default:
                throw XahauTransactionException.Value(path, "The value is null. Leave the member out instead.");
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> ElementMembers(JsonElement element, string path)
    {
        foreach (JsonProperty member in element.EnumerateObject())
            yield return KeyValuePair.Create<string, object?>(Text(() => member.Name, path), member.Value);
    }

    /// <summary>Half of a surrogate pair, written as an escape, is valid JSON and no text.</summary>
    private static string Text(Func<string> read, string path)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            throw NoText(path);
        }
    }

    private static string WellFormed(string text, string path)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogate(text[i]) && !char.IsSurrogatePair(text, i++))
                throw NoText(path);
        }
        return text;
    }

    private static XahauTransactionException NoText(string path)
        => XahauTransactionException.Value(path, "There is half of a surrogate pair, which is no character.");

    private static JsonValue Number(ulong number)
        => number <= long.MaxValue ? JsonValue.Create((long)number) : JsonValue.Create(number);
}
