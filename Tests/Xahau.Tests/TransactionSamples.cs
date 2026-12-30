using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Xahau.Models.Transactions;

namespace Xahau.Tests
{
    /// <summary>
    /// Marks a static field with transactions made by hand, in any test class: for each type the members of its JSON
    /// without braces and without those that every transaction has, with every field that the table gives the type.
    /// <c>TestUInheritedTransactions</c> reads, writes and encodes each of them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class TransactionSamplesAttribute : Attribute
    {
    }

    internal static class TransactionSamples
    {
        internal static IReadOnlyList<(XahauTransactionType Type, string Fields)> All { get; } =
            typeof(TransactionSamples).Assembly.GetTypes()
                .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(field => field.GetCustomAttribute<TransactionSamplesAttribute>() is not null)
                .SelectMany(field => (IReadOnlyDictionary<XahauTransactionType, string>)field.GetValue(null)!)
                .Select(sample => (sample.Key, sample.Value))
                .ToList();
    }
}
