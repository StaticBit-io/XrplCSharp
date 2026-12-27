using System;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Transactions;

namespace Xahau.Engine.Tests;

/// <summary>What the classes of <see cref="AmendmentClasses"/> rest on in the transactions of the library.</summary>
[TestClass]
public class TestUTransactionFields
{
    /// <summary>
    /// A node without NamedHooks refuses HookName, JsonTx brings Time, and Credentials brings CredentialIDs. A class that
    /// gets one of them needs the rule of that amendment for its quote.
    /// </summary>
    [TestMethod]
    public void TestUNoTransactionThatIsSent_HasHookNameTimeOrCredentials()
    {
        Type[] sendable = typeof(XahauTransaction).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(XahauTransaction)))
            .ToArray();
        CollectionAssert.Contains(sendable, typeof(Payment));
        CollectionAssert.Contains(sendable, typeof(OfferCreate));

        string[] found = sendable
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(p => (Type: t.Name, Name: p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name)))
            .Where(p => p.Name is "HookName" or "Time" or "CredentialIDs")
            .Select(p => $"{p.Type}.{p.Name}")
            .ToArray();

        Assert.AreEqual(string.Empty, string.Join(", ", found));
    }
}
