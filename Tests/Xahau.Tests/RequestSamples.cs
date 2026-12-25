using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;

using Xahau.Models.Transactions;

namespace Xahau.Tests
{
    /// <summary>
    /// Marks a static field with transactions to send, <c>IReadOnlyList&lt;XahauTransaction&gt;</c>, in any test class.
    /// <c>TestURequestClasses</c> runs on all of them. The samples of a class together have to set every member it adds. They need
    /// none of the four fields that autofill supplies.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class RequestSamplesAttribute : Attribute
    {
    }

    /// <summary>The classes with which a user makes transactions, found by reflection.</summary>
    internal static class RequestSamples
    {
        /// <summary>Every class for sending.</summary>
        internal static IReadOnlyList<Type> Classes { get; } =
            typeof(XahauTransaction).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(XahauTransaction)))
                .OrderBy(type => type.Name, StringComparer.Ordinal)
                .ToList();

        internal static IReadOnlyList<XahauTransaction> All { get; } =
            typeof(RequestSamples).Assembly.GetTypes()
                .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(field => field.GetCustomAttribute<RequestSamplesAttribute>() is not null)
                .SelectMany(field => (IReadOnlyList<XahauTransaction>)field.GetValue(null)!)
                .ToList();

        /// <summary>An object on which nothing was set, not even what the compiler asks for.</summary>
        internal static XahauTransaction Empty(Type model) => (XahauTransaction)Activator.CreateInstance(model)!;

        /// <summary>The members with a place in the JSON, those of the base class too.</summary>
        internal static IReadOnlyList<JsonPropertyInfo> Members(Type model)
            => MemberTypes.Own(typeof(XahauTransaction)).Concat(MemberTypes.Own(model)).ToList();

        internal static object? Value(this JsonPropertyInfo member, XahauTransaction transaction)
            => ((PropertyInfo)member.AttributeProvider!).GetValue(transaction);
    }
}
