using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Xahau.Json.Converters;

namespace Xahau.Json;

/// <summary>The serializer options of the models of Xahau.</summary>
/// <remarks>
/// Names of members are matched with their case, a member that is <c>null</c> is not written, and a member that is
/// there twice is an error.
/// </remarks>
public static class XahauJsonOptions
{
    /// <summary>
    /// The options to read and write the models with. Read-only and shared. A member that a model does not have is
    /// ignored, except in an amount, an issue or a path step, which refuse it.
    /// </summary>
    public static JsonSerializerOptions Default { get; } = ReadOnly(Create());

    /// <summary>
    /// Options that also record every member that the models do not have, at any depth, instead of ignoring or
    /// refusing it. Contradictory values are still errors. Meant for tests and diagnostics: each value is read twice.
    /// </summary>
    /// <param name="unknownMembers">
    /// Receives the path of each such member from the value that was deserialized, such as
    /// <c>Paths[0][1].type_hex</c>. It is added to as often as the member is met and is not synchronized.
    /// </param>
    /// <returns>New read-only options for <paramref name="unknownMembers"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="unknownMembers"/> is <c>null</c>.</exception>
    public static JsonSerializerOptions CreateStrict(ICollection<string> unknownMembers)
    {
        ArgumentNullException.ThrowIfNull(unknownMembers);

        // The values are read by options of their own, which pass over what the walk has already recorded.
        JsonSerializerOptions reading = Create();
        reading.Converters.Add(new XahauAmountConverter(ignoreUnknown: true));
        reading.Converters.Add(new XahauDeliveredAmountConverter(ignoreUnknown: true));
        reading.Converters.Add(new XahauIssueConverter(ignoreUnknown: true));
        reading.Converters.Add(new XahauPathStepConverter(ignoreUnknown: true));

        JsonSerializerOptions strict = Create();
        strict.Converters.Add(new StrictConverterFactory(ReadOnly(reading), unknownMembers));
        return ReadOnly(strict);
    }

    private static JsonSerializerOptions Create() => new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private static JsonSerializerOptions ReadOnly(JsonSerializerOptions options)
    {
        options.MakeReadOnly();
        return options;
    }
}
