using System;
using System.Collections.Generic;

namespace Xahau.Json;

/// <summary>
/// The inner object a nested class stands for, where its name is not that of the class: the name the network has for the
/// field that holds it, as <c>inner-objects.json</c> lists it. A class that stands under several names gives them all.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class InnerObjectAttribute : Attribute
{
    internal InnerObjectAttribute(params string[] names) => Names = names;

    internal IReadOnlyList<string> Names { get; }

    /// <summary>
    /// Members of the inner object that the class does not have, because what it is read from never holds them.
    /// </summary>
    public string[]? Without { get; set; }

    /// <summary>Why <see cref="Without"/> is left out.</summary>
    public string? Because { get; set; }
}
