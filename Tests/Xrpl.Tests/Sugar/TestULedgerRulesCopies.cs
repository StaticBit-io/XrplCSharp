using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec.Numbers;
using Xrpl.Sugar;

namespace XrplTests.Xrpl.Sugar;

/// <summary>
/// The copies <see cref="LedgerRules"/> makes of itself keep every instance field, the backing
/// fields of its properties included: each is first given a value that rules built without
/// arguments do not have, so a property or field added later and left out of a copy fails here.
/// </summary>
[TestClass]
public class TestULedgerRulesCopies
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static FieldInfo[] Fields() => typeof(LedgerRules).GetFields(Instance);

    /// <summary>The name of the property a backing field belongs to, or of the field itself.</summary>
    private static string Name(FieldInfo field) =>
        field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>')] : field.Name;

    /// <summary>A value the field does not have in rules built without arguments.</summary>
    private static object NotTheDefault(FieldInfo field, object value)
    {
        Type type = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
        if (type == typeof(bool))
            return value is bool flag ? !flag : false;
        if (type.IsEnum)
            return Enum.GetValues(type).Cast<object>().First(candidate => !candidate.Equals(value));

        Assert.Fail($"{Name(field)}: the test has no value for {field.FieldType}.");
        return null;
    }

    private static void Set(LedgerRules rules, string name, object value) =>
        Fields().Single(field => Name(field) == name).SetValue(rules, value);

    private static LedgerRules EveryFieldChanged()
    {
        LedgerRules defaults = new LedgerRules();
        LedgerRules rules = new LedgerRules();
        foreach (FieldInfo field in Fields())
            field.SetValue(rules, NotTheDefault(field, field.GetValue(defaults)));

        foreach (FieldInfo field in Fields())
            Assert.AreNotEqual(field.GetValue(defaults), field.GetValue(rules), Name(field));

        return rules;
    }

    private static void AssertCopy(LedgerRules source, LedgerRules copy, Dictionary<string, object> changed)
    {
        Assert.AreNotSame(source, copy);
        foreach (FieldInfo field in Fields())
        {
            object expected = changed.TryGetValue(Name(field), out object value) ? value : field.GetValue(source);
            Assert.AreEqual(expected, field.GetValue(copy), Name(field));
        }
    }

    [TestMethod]
    public void TestUWithMPTokensV2_KeepsEveryOtherField()
    {
        LedgerRules rules = EveryFieldChanged();
        Set(rules, nameof(LedgerRules.LargeNumbers), false);
        Set(rules, nameof(LedgerRules.MPTokensV2), false);

        AssertCopy(rules, rules.WithMPTokensV2(), new Dictionary<string, object>
        {
            [nameof(LedgerRules.LargeNumbers)] = true,
            [nameof(LedgerRules.MPTokensV2)] = true,
        });
    }

    [TestMethod]
    public void TestUWithRounding_KeepsEveryOtherField()
    {
        LedgerRules rules = EveryFieldChanged();

        AssertCopy(rules, rules.WithRounding(NumberRounding.ToNearest), new Dictionary<string, object>
        {
            [nameof(LedgerRules.AmbientRounding)] = NumberRounding.ToNearest,
        });
    }

    [TestMethod]
    public void TestUOutsideOfTransaction_KeepsEveryOtherField()
    {
        LedgerRules rules = EveryFieldChanged();
        Set(rules, nameof(LedgerRules.OutsideTransaction), false);

        AssertCopy(rules, rules.OutsideOfTransaction(), new Dictionary<string, object>
        {
            [nameof(LedgerRules.OutsideTransaction)] = true,
        });
    }
}
