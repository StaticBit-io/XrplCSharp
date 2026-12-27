using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec.Numbers;
using Xrpl.Sugar;

namespace XrplTests.Xrpl.Sugar;

/// <summary>
/// The copies <see cref="LedgerRules"/> makes of itself keep every property, also one added later:
/// a property the test cannot set fails it.
/// </summary>
[TestClass]
public class TestULedgerRulesCopies
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static IEnumerable<PropertyInfo> Settable() =>
        typeof(LedgerRules).GetProperties(Instance).Where(property => property.SetMethod != null);

    /// <summary>A value the property does not have in rules built without arguments.</summary>
    private static object NotTheDefault(PropertyInfo property, object value)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type == typeof(bool))
            return value is bool flag ? !flag : false;
        if (type.IsEnum)
            return Enum.GetValues(type).Cast<object>().First(candidate => !candidate.Equals(value));

        Assert.Fail($"{property.Name}: the test has no value for {property.PropertyType}.");
        return null;
    }

    private static LedgerRules EveryPropertyChanged()
    {
        LedgerRules defaults = new LedgerRules();
        LedgerRules rules = new LedgerRules();
        foreach (PropertyInfo property in Settable())
            property.SetValue(rules, NotTheDefault(property, property.GetValue(defaults)));

        foreach (PropertyInfo property in Settable())
            Assert.AreNotEqual(property.GetValue(defaults), property.GetValue(rules), property.Name);

        return rules;
    }

    private static void AssertCopy(LedgerRules source, LedgerRules copy, Dictionary<string, object> changed)
    {
        Assert.AreNotSame(source, copy);
        foreach (PropertyInfo property in Settable())
        {
            object expected = changed.TryGetValue(property.Name, out object value) ? value : property.GetValue(source);
            Assert.AreEqual(expected, property.GetValue(copy), property.Name);
        }
    }

    [TestMethod]
    public void TestUWithMPTokensV2_KeepsEveryOtherProperty()
    {
        LedgerRules rules = EveryPropertyChanged();

        AssertCopy(rules, rules.WithMPTokensV2(), new Dictionary<string, object>
        {
            [nameof(LedgerRules.LargeNumbers)] = true,
            [nameof(LedgerRules.MPTokensV2)] = true,
        });
    }

    [TestMethod]
    public void TestUWithRounding_KeepsEveryOtherProperty()
    {
        LedgerRules rules = EveryPropertyChanged();

        AssertCopy(rules, rules.WithRounding(NumberRounding.ToNearest), new Dictionary<string, object>
        {
            [nameof(LedgerRules.AmbientRounding)] = NumberRounding.ToNearest,
        });
    }

    [TestMethod]
    public void TestUOutsideOfTransaction_KeepsEveryOtherProperty()
    {
        LedgerRules rules = EveryPropertyChanged();
        typeof(LedgerRules).GetProperty(nameof(LedgerRules.OutsideTransaction), Instance)!.SetValue(rules, false);

        AssertCopy(rules, rules.OutsideOfTransaction(), new Dictionary<string, object>
        {
            [nameof(LedgerRules.OutsideTransaction)] = true,
        });
    }
}
