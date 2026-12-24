using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Xahau.Json.Converters;

namespace Xahau.Json;

/// <summary>The serializer options of the models of Xahau.</summary>
/// <remarks>
/// Names of members are matched with their case, a member that is <c>null</c> is not written, and a known member that
/// is there twice is an error.
/// </remarks>
public static class XahauJsonOptions
{
    /// <summary>
    /// The options to read and write the models with. Read-only and shared. A member that a model does not have is
    /// ignored, in an amount, an issue or a path step too.
    /// </summary>
    public static JsonSerializerOptions Default { get; } = ReadOnly(Create());

    /// <summary>
    /// The options for what goes into the codec or to a node. They differ from <see cref="Default"/> in one currency:
    /// 0x00..01, which a node prints as <c>1</c> but neither a node nor the codec reads. It is written as 40 hex digits.
    /// <see cref="Default"/> keeps the text, so that a model writes the JSON it was read from.
    /// </summary>
    internal static JsonSerializerOptions Outgoing { get; } = ReadOnly(CreateOutgoing());

    /// <summary>
    /// Options that also record every member that the models do not have, at any depth, which
    /// <see cref="Default"/> ignores silently. Contradictory values are still errors. Meant for tests and diagnostics: each value is read twice.
    /// </summary>
    /// <param name="unknownMembers">
    /// Receives the path of each such member from the value that was deserialized, such as
    /// <c>Paths[0][1].type_hex</c>. It is added to as often as the member is met and is not synchronized.
    /// </param>
    /// <returns>New read-only options for <paramref name="unknownMembers"/>.</returns>
    /// <remarks>
    /// Deserializing with them throws <see cref="InvalidOperationException"/> where an object or array is read by a
    /// converter that strict mode cannot look into.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="unknownMembers"/> is <c>null</c>.</exception>
    public static JsonSerializerOptions CreateStrict(ICollection<string> unknownMembers)
    {
        ArgumentNullException.ThrowIfNull(unknownMembers);

        JsonSerializerOptions strict = Create();
        strict.Converters.Add(new StrictConverterFactory(Default, unknownMembers));
        return ReadOnly(strict);
    }

    private static JsonSerializerOptions CreateOutgoing()
    {
        JsonSerializerOptions outgoing = Create();
        // Converters in the options go before the ones that the types name.
        outgoing.Converters.Add(new XahauAmountConverter { IsOutgoing = true });
        outgoing.Converters.Add(new XahauIssueConverter { IsOutgoing = true });
        outgoing.Converters.Add(new XahauPathStepConverter { IsOutgoing = true });
        return outgoing;
    }

    private static JsonSerializerOptions Create() => new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
        // Refuses null in a property that is not nullable. That the member is absent is an error only with [JsonRequired].
        RespectNullableAnnotations = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private static JsonSerializerOptions ReadOnly(JsonSerializerOptions options)
    {
        options.MakeReadOnly();
        return options;
    }
}
