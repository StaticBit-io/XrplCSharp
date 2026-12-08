using Microsoft.VisualStudio.TestTools.UnitTesting;

using System.Collections.Generic;

using Xrpl.BinaryCodec.Numbers;
using Xrpl.Models.Methods;
using Xrpl.Sugar;

namespace XrplTests.Xrpl.Sugar;

[TestClass]
public class TestULedgerRules
{
    private static ServerFeatures Enabled(params string[] names)
    {
        Dictionary<string, FeatureInfo> features = new Dictionary<string, FeatureInfo>();
        for (int i = 0; i < names.Length; i++)
            features[i.ToString("X64")] = new FeatureInfo { Name = names[i], Enabled = true };

        return new ServerFeatures { Features = features };
    }

    /// <summary>
    /// <c>setCurrentTransactionRules</c>: SingleAssetVault, LendingProtocol and MPTokensV2 each
    /// switch <c>Number</c> to the large mantissa; without them it stays small.
    /// </summary>
    [TestMethod]
    [DataRow("SingleAssetVault")]
    [DataRow("LendingProtocol")]
    [DataRow("MPTokensV2")]
    public void LargeNumbersFollowEachAmendmentThatSelectsThem(string amendment)
    {
        LedgerRules rules = LedgerRules.FromFeatures(Enabled(amendment, "fixCleanup3_3_0"));

        Assert.IsTrue(rules.LargeNumbers);
        Assert.AreEqual(NumberMantissaScale.Large330, rules.Context.Scale);
    }

    [TestMethod]
    public void NumbersStaySmallWithoutThoseAmendments()
    {
        LedgerRules rules = LedgerRules.FromFeatures(Enabled("fixCleanup3_3_0", "fixAMMv1_3"));

        Assert.IsFalse(rules.LargeNumbers);
        Assert.IsFalse(rules.MPTokensV2);
        Assert.AreEqual(NumberMantissaScale.Small, rules.Context.Scale);
    }

    [TestMethod]
    public void MPTokensV2IsReadAlongsideTheScale()
    {
        LedgerRules rules = LedgerRules.FromFeatures(Enabled("MPTokensV2", "fixCleanup3_2_0"));

        Assert.IsTrue(rules.MPTokensV2);
        Assert.AreEqual(NumberMantissaScale.Large320, rules.Context.Scale);
    }

    /// <summary>
    /// rippled retired <c>fixAMMv1_1</c> (#8226): the node runs it whatever the ledger records,
    /// and <c>feature</c> reports it disabled on a ledger that never enabled it.
    /// </summary>
    [TestMethod]
    public void RetiredFixAMMv1_1IsOnWhateverTheNodeReports()
    {
        LedgerRules rules = LedgerRules.FromFeatures(Enabled("fixCleanup3_3_0"));

        Assert.IsTrue(rules.FixAMMv1_1);
        Assert.IsTrue(rules.CurrentFixAMMv1_1);
    }

    /// <summary>
    /// rippled retired <c>fixFillOrKill</c> (#7366): the node runs it whatever the ledger records,
    /// and <c>feature</c> reports it disabled, vetoed as obsolete, on a ledger that never enabled it.
    /// </summary>
    [TestMethod]
    public void RetiredFixFillOrKillIsOnWhateverTheNodeReports()
    {
        Dictionary<string, FeatureInfo> features = new Dictionary<string, FeatureInfo>
        {
            [0.ToString("X64")] = new FeatureInfo { Name = "fixFillOrKill", Enabled = false },
        };

        LedgerRules rules = LedgerRules.FromFeatures(new ServerFeatures { Features = features });

        Assert.IsTrue(rules.FixFillOrKill);
    }

    private static ServerFeatures Listed(params (string Name, bool Enabled, bool Supported)[] entries)
    {
        Dictionary<string, FeatureInfo> features = new Dictionary<string, FeatureInfo>();
        for (int i = 0; i < entries.Length; i++)
        {
            features[i.ToString("X64")] = new FeatureInfo
            {
                Name = entries[i].Name,
                Enabled = entries[i].Enabled,
                Supported = entries[i].Supported,
            };
        }

        return new ServerFeatures { Features = features };
    }

    /// <summary>
    /// A regular node: an amendment it supports but the ledger has not enabled is off.
    /// </summary>
    [TestMethod]
    public void WithoutConfigPresets_SupportedButDisabledIsOff()
    {
        LedgerRules rules = LedgerRules.FromFeatures(Listed(
            ("fixAMMv1_3", false, true),
            ("MPTokensV2", false, true)));

        Assert.IsFalse(rules.FixAMMv1_3);
        Assert.IsFalse(rules.MPTokensV2);
        Assert.IsFalse(rules.LargeNumbers);
    }

    /// <summary>
    /// A node that applies amendments from its <c>[features]</c> stanza reports them disabled:
    /// with <c>configPresets</c> each supported one counts as enabled, an unsupported one does not.
    /// </summary>
    [TestMethod]
    public void WithConfigPresets_SupportedCountsAsEnabled()
    {
        LedgerRules rules = LedgerRules.FromFeatures(
            Listed(
                ("fixAMMv1_3", false, true),
                ("MPTokensV2", false, true),
                ("fixCleanup3_5_0", false, true),
                ("LendingProtocolV1_1", false, false)),
            configPresets: true);

        Assert.IsTrue(rules.FixAMMv1_3);
        Assert.IsTrue(rules.MPTokensV2);
        Assert.IsTrue(rules.LargeNumbers);
        Assert.IsTrue(rules.FixCleanup3_5_0);
        Assert.IsFalse(rules.LendingProtocolV1_1);
        Assert.IsFalse(rules.FixCleanup3_2_0, "not listed");
    }

    /// <summary>
    /// Whether the node is 3.5.0 or later follows from the response naming <c>fixCleanup3_5_0</c>,
    /// whatever its state and the presets, and decides the AMM swap rounding outside a transaction.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NodeVersion_FollowsTheListingWhateverThePresets(bool configPresets)
    {
        LedgerRules newer = LedgerRules.FromFeatures(Listed(("fixCleanup3_5_0", false, false)), configPresets);
        LedgerRules older = LedgerRules.FromFeatures(Listed(("fixCleanup3_4_0", true, true)), configPresets);

        Assert.AreEqual(true, newer.FixCleanup3_5_0Known);
        Assert.IsTrue(newer.OutsideOfTransaction().CurrentFixAMMv1_1);
        Assert.AreEqual(false, older.FixCleanup3_5_0Known);
        Assert.IsFalse(older.OutsideOfTransaction().CurrentFixAMMv1_1);
    }

    [TestMethod]
    public void NullFeatures_Throws()
    {
        Assert.ThrowsExactly<System.ArgumentNullException>(() => LedgerRules.FromFeatures(null));
    }
}
