using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;
using Xahau.Quotes;

using Xrpl.BinaryCodec.Numbers;
using Xrpl.Sugar;

namespace Xahau.Engine.Tests;

/// <summary>The rules of the engine for the amendments of a ledger.</summary>
[TestClass]
public class TestUEngineRules
{
    private static readonly string Unknown = new string('A', 64);

    private static string Id(string name) => Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(name)), 0, 32);

    /// <summary>What the ledger of the pinned network lists.</summary>
    private static List<string> Network() =>
        XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id).ToList();

    private static List<string> With(params string[] names) => Network().Concat(names.Select(Id)).ToList();

    private static List<string> Without(string name)
    {
        List<string> enabled = Network();
        enabled.Remove(Id(name));
        return enabled;
    }

    private static EngineRules From(List<string> enabled, params string[] accepted) => EngineRules.From(enabled, accepted);

    private static XahauQuoteUnsupportedException Refused(List<string> enabled, params string[] accepted) =>
        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => EngineRules.From(enabled, accepted));

    private static string Named(XahauQuoteUnsupportedException refusal) => string.Join(
        " ", refusal.Amendments.Select(a => $"{a.Name ?? a.Id}:{a.IsSupported}").Order(StringComparer.Ordinal));

    [TestMethod]
    public void TestUTheNetwork_HasTheOldArithmeticAndLocks()
    {
        EngineRules rules = From(Network());

        Assert.IsTrue(rules.Rules.AmountsBeforeNumber);
        Assert.AreEqual(NumberRounding.TowardsZero, rules.Rules.AmountRounding);
        Assert.AreEqual(NumberRounding.ToNearest, rules.Rules.AmbientRounding);
        Assert.IsTrue(rules.Rules.LockedBalances);
        Assert.IsTrue(rules.Rules.LayeredDebits);
        Assert.IsTrue(rules.Rules.FixReducedOffersV2);
        Assert.IsTrue(rules.Rules.FixFillOrKill);
        Assert.IsTrue(rules.GenesisSequence);
        Assert.IsFalse(rules.LedgerSequenceForNewAccounts);
        Assert.AreEqual(0, rules.Accepted.Count);
    }

    [TestMethod]
    public void TestUEachRule_FollowsItsAmendment()
    {
        LedgerRules rounded = From(With("fixUniversalNumber")).Rules;
        Assert.IsFalse(rounded.AmountsBeforeNumber);
        Assert.AreEqual(rounded.AmbientRounding, rounded.AmountRounding);
        Assert.IsTrue(rounded.LayeredDebits);

        Assert.IsFalse(From(Without("PaychanAndEscrowForTokens")).Rules.LockedBalances);
        Assert.IsFalse(From(Without("fixReducedOffersV2")).Rules.FixReducedOffersV2);
        Assert.IsFalse(From(Without("fixFillOrKill")).Rules.FixFillOrKill);
        Assert.IsFalse(From(Without("XahauGenesis")).GenesisSequence);
        Assert.IsTrue(From(With("DeletableAccounts")).LedgerSequenceForNewAccounts);
    }

    [TestMethod]
    public void TestUAnAmendmentTheEngineAssumes_RefusesWhenItIsOff()
    {
        XahauQuoteUnsupportedException refusal = Refused(Without("FlowCross"));

        Assert.AreEqual("FlowCross:True", Named(refusal));
        Assert.AreEqual(Id("FlowCross"), refusal.Amendments[0].Id);
        StringAssert.Contains(refusal.Message, "FlowCross");
    }

    [TestMethod]
    public void TestUARetiredAmendment_NeedNotBeListed()
    {
        From(Without("TickSize"));
        From(With("TickSize", "fix1373"));
    }

    [TestMethod]
    public void TestUAmm_IsRefusedAlsoWhenItsIdIsAccepted()
    {
        Assert.AreEqual("AMM:False", Named(Refused(With("AMM"))));
        Assert.AreEqual("AMM:False", Named(Refused(With("AMM"), Id("AMM"))));
    }

    [TestMethod]
    public void TestUAnUnknownAmendment_IsRefusedUnlessItsIdIsAccepted()
    {
        List<string> enabled = Network().Append(Unknown).ToList();

        XahauQuoteUnsupportedException refusal = Refused(enabled);
        Assert.AreEqual($"{Unknown}:False", Named(refusal));
        Assert.IsNull(refusal.Amendments[0].Name);

        CollectionAssert.AreEqual(new[] { Unknown }, From(enabled, Unknown).Accepted.ToArray());
        CollectionAssert.AreEqual(new[] { Unknown }, From(enabled, Unknown.ToLowerInvariant()).Accepted.ToArray());
        CollectionAssert.AreEqual(
            new[] { Unknown },
            From(Network().Append(Unknown.ToLowerInvariant()).ToList(), Unknown).Accepted.ToArray());
    }

    [TestMethod]
    public void TestUEveryAmendmentInTheWay_IsNamed()
    {
        List<string> enabled = Without("FlowCross");
        enabled.Add(Id("AMM"));
        enabled.Add(Unknown);

        Assert.AreEqual($"{Unknown}:False AMM:False FlowCross:True", Named(Refused(enabled)));
    }

    [TestMethod]
    public void TestUAccepted_HasOnlyWhatIsEnabledAndUnknown()
        => Assert.AreEqual(0, From(Network(), Unknown, Id("Touch")).Accepted.Count);

    /// <summary>
    /// A default of <see cref="LedgerRules"/> is a rule of the XRP Ledger, so a property added later is not to keep it
    /// here by being forgotten.
    /// </summary>
    [TestMethod]
    public void TestUEveryPropertyOfTheRules_IsSetOnPurpose()
    {
        Dictionary<string, object> expected = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["FixCleanup3_1_3"] = false,
            ["FixCleanup3_2_0"] = false,
            ["FixCleanup3_3_0"] = false,
            ["FixCleanup3_4_0"] = false,
            ["FixCleanup3_5_0"] = false,
            ["FixCleanup3_5_0Known"] = false,
            ["LargeNumbers"] = false,
            ["FixAMMv1_1"] = false,
            ["FixAMMv1_2"] = false,
            ["FixAMMv1_3"] = false,
            ["MPTokensV2"] = false,
            ["LendingProtocolV1_1"] = false,
            ["FixReducedOffersV2"] = true,
            ["FixFillOrKill"] = true,
            ["AmountsBeforeNumber"] = true,
            ["LockedBalances"] = true,
            ["LayeredDebits"] = true,
        };
        PropertyInfo[] init = typeof(LedgerRules)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(p => p.SetMethod != null && p.SetMethod.ReturnParameter.GetRequiredCustomModifiers()
                .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit"))
            .ToArray();

        CollectionAssert.AreEqual(
            expected.Keys.Order(StringComparer.Ordinal).ToArray(),
            init.Select(p => p.Name).Order(StringComparer.Ordinal).ToArray(),
            "A property of LedgerRules has to be set by EngineRules.From and named here.");
        LedgerRules rules = From(Network()).Rules;
        foreach (PropertyInfo property in init)
            Assert.AreEqual(expected[property.Name], property.GetValue(rules), property.Name);
    }
}
