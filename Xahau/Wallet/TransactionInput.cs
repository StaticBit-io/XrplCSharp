using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Wallet;

/// <summary>
/// Copies what a caller gives as a transaction into JSON of its own, which holds only texts, whole numbers, objects and
/// arrays.
/// </summary>
/// <remarks>
/// <para>
/// The copy is what is checked and signed, so a caller that changes his object meanwhile changes nothing. It also takes away
/// the ways in which one value can be read in two: a member that is there twice, a number such as <c>21337.0</c>, and a
/// <see cref="double"/>, whose text is not always the number that was meant.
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

    [GeneratedRegex(@"\A(0|-?[1-9][0-9]*)\z")]
    private static partial Regex WholeNumber();

    /// <exception cref="XahauTransactionException">Something in it is not taken. The message has the path.</exception>
    internal static JsonObject Copy(object transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return Value(transaction, string.Empty, 0) as JsonObject
            ?? throw new XahauTransactionException("A transaction is an object with named members.");
    }

    internal static string Join(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static JsonNode Value(object? value, string path, int depth)
    {
        if (depth > MaxDepth)
            throw XahauTransactionException.At(path, "The transaction is nested too deeply.");

        switch (value)
        {
            case null:
                throw XahauTransactionException.At(path, "The value is null. Leave the member out instead.");
            case JsonNode node:
                RefuseRepeatedMembers(node, path);
                return Node(node, path, depth);
            case JsonElement element:
                return Element(element, path, depth);
            case string text:
                return JsonValue.Create(text)!;
            case bool flag:
                return JsonValue.Create(flag);
            case XahauTransactionType type:
                return Enum.IsDefined(type) && type != XahauTransactionType.Unknown
                    ? JsonValue.Create(type.ToString())!
                    : throw XahauTransactionException.At(path, "This is not a type of transaction.");
            case sbyte or byte or short or ushort or int or uint or long:
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            case ulong number:
                return Number(number);
            case float or double or Half:
                throw XahauTransactionException.At(
                    path,
                    $"A {value.GetType().Name} is not taken, because it may not be the number that was meant. Give an "
                    + "amount as text, and any other number as an integer.");
            case decimal:
                throw XahauTransactionException.At(
                    path, "A Decimal is not taken. Give an amount as text, and any other number as an integer.");
            case byte[]:
                throw XahauTransactionException.At(path, "Bytes are given as text in hex.");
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
                throw XahauTransactionException.At(path, $"A value of the type {value.GetType().Name} is not taken.");
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> Entries(IDictionary dictionary, string path)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is not string name)
                throw XahauTransactionException.At(path, "The keys of a dictionary have to be texts.");
            yield return KeyValuePair.Create(name, entry.Value);
        }
    }

    private static JsonObject Members(IEnumerable<KeyValuePair<string, object?>> members, string path, int depth)
    {
        JsonObject copy = new();
        foreach ((string name, object? value) in members)
        {
            string place = Join(path, name);
            if (copy.ContainsKey(name))
                throw XahauTransactionException.At(place, "The member is there twice.");
            copy[name] = Value(value, place, depth + 1);
        }
        return copy;
    }

    private static JsonArray Items(IEnumerable items, string path, int depth)
    {
        JsonArray copy = new();
        foreach (object? item in items)
        {
            copy.Add(Value(item, $"{path}[{copy.Count}]", depth + 1));
        }
        return copy;
    }

    private static JsonNode Node(JsonNode node, string path, int depth)
    {
        switch (node)
        {
            case JsonObject members:
                return Members(NodeMembers(members), path, depth);
            case JsonArray items:
                return Items(items, path, depth);
            default:
                JsonValue scalar = node.AsValue();
                // The value a program put in keeps its type, so that a double is seen as one. Parsed text is an element.
                if (scalar.TryGetValue(out object? held) && held is not null and not JsonNode)
                    return Value(held, path, depth);
                using (JsonDocument document = JsonDocument.Parse(scalar.ToJsonString()))
                {
                    return Element(document.RootElement, path, depth);
                }
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> NodeMembers(JsonObject members)
    {
        foreach ((string name, JsonNode? value) in members)
            yield return KeyValuePair.Create<string, object?>(name, value);
    }

    private static JsonNode Element(JsonElement element, string path, int depth)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return Members(ElementMembers(element), path, depth);
            case JsonValueKind.Array:
                return Items(element.EnumerateArray(), path, depth);
            case JsonValueKind.String:
                return JsonValue.Create(element.GetString()!)!;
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
                throw XahauTransactionException.At(
                    path, $"The number {element.GetRawText()} is not a whole one in plain digits that fits into 64 bits.");
            default:
                throw XahauTransactionException.At(path, "The value is null. Leave the member out instead.");
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> ElementMembers(JsonElement element)
    {
        foreach (JsonProperty member in element.EnumerateObject())
            yield return KeyValuePair.Create<string, object?>(member.Name, member.Value);
    }

    private static JsonValue Number(ulong number)
        => number <= long.MaxValue ? JsonValue.Create((long)number) : JsonValue.Create(number);

    /// <summary>
    /// A <see cref="JsonObject"/> made from text keeps a repeated member until it is read, and then throws or drops one of
    /// them. Its text still has both.
    /// </summary>
    private static void RefuseRepeatedMembers(JsonNode node, string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                node.ToJsonString(), new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw XahauTransactionException.At(path, $"The JSON cannot be read without doubt: {e.Message}", e);
        }
    }
}
