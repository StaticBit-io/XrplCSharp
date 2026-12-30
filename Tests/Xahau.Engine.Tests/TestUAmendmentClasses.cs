using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

namespace Xahau.Engine.Tests;

/// <summary>Every amendment of the pinned release has a class, with a reason.</summary>
[TestClass]
public class TestUAmendmentClasses
{
    /// <summary>
    /// Asked outside the files that are searched, or nowhere since they were retired, and yet worth a reason of their own.
    /// </summary>
    private static readonly string[] ReasonedThoughNotAsked =
    {
        "AMMClawback", "PermissionedDomains", "TickSize", "XChainBridge", "fix1373",
    };

    private sealed record Listed(string Name, string Id, bool Supported, bool Retired, IReadOnlyList<string> AskedIn);

    private static IReadOnlyList<Listed> Json() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "amendments.json")))!["amendments"]!.AsArray()
            .Select(a => new Listed(
                a!["name"]!.GetValue<string>(),
                a["id"]!.GetValue<string>(),
                a["supported"]!.GetValue<bool>(),
                a["retired"]!.GetValue<bool>(),
                a["askedIn"]!.AsArray().Select(path => path!.GetValue<string>()).ToList()))
            .ToList();

    private static string Macro() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "features.macro"));

    /// <summary>The names of <c>features.macro</c> that have no class, and the classed names that it no longer has.</summary>
    private static string Differences(string macro)
    {
        string[] declared = Regex
            .Matches(macro, @"^XRPL_(?<kind>FEATURE|FIX|RETIRE)\s*\(\s*(?<name>\w+)", RegexOptions.Multiline)
            .Select(m => (m.Groups["kind"].Value == "FIX" ? "fix" : string.Empty) + m.Groups["name"].Value)
            .ToArray();
        string[] classed = AmendmentClasses.All.Select(a => a.Name).ToArray();
        return string.Join(", ", declared.Except(classed).Select(n => "+" + n).Concat(classed.Except(declared).Select(n => "-" + n)));
    }

    [TestMethod]
    public void TestUEveryAmendmentOfTheRelease_HasAClass()
    {
        Assert.AreEqual(string.Empty, Differences(Macro()), "Class them in Xahau/Engine/AmendmentClasses.cs.");
        Assert.AreEqual(127, AmendmentClasses.All.Count);
    }

    [TestMethod]
    public void TestUANewAmendment_IsNamed()
        => Assert.AreEqual(
            "+fixSomethingNew, +Unheard",
            Differences(Macro() + "\nXRPL_FIX    (SomethingNew, Supported::yes, VoteBehavior::DefaultNo)"
                + "\nXRPL_FEATURE(Unheard, Supported::no,  VoteBehavior::DefaultNo)\n"));

    [TestMethod]
    public void TestUNamesIdsSupportAndRetirement_AreThoseOfTheList()
    {
        string[] listed = Json().Select(a => $"{a.Name} {a.Id} {a.Supported} {a.Retired}")
            .Order(StringComparer.Ordinal).ToArray();
        string[] classed = AmendmentClasses.All.Select(a => $"{a.Name} {a.Id} {a.Supported} {a.Retired}")
            .Order(StringComparer.Ordinal).ToArray();

        CollectionAssert.AreEqual(listed, classed, string.Join(", ", listed.Except(classed).Concat(classed.Except(listed))));
    }

    [TestMethod]
    public void TestUTheFilesThatAsk_AreThoseThatWereRead()
    {
        string[] reviewed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ReviewedAskedIn.txt"))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray();
        string[] listed = Json().Where(a => a.AskedIn.Count > 0)
            .Select(a => $"{a.Name}: {string.Join(' ', a.AskedIn)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.AreEqual(
            string.Empty,
            string.Join(Environment.NewLine, listed.Except(reviewed).Select(l => "+ " + l)
                .Concat(reviewed.Except(listed).Select(l => "- " + l))),
            "The node asks elsewhere than it did: read the places, check the class, then correct ReviewedAskedIn.txt.");
        CollectionAssert.AreEqual(listed, reviewed);
    }

    [TestMethod]
    public void TestUNoUnsupportedAmendment_IsRetired()
        => Assert.AreEqual(string.Empty, string.Join(", ", AmendmentClasses.All
            .Where(a => a.Class == AmendmentClass.Unsupported && a.Retired).Select(a => a.Name)));

    [TestMethod]
    public void TestUTheAmendmentsOfTheNode_AreInTheTable()
    {
        foreach (XahauAmendment amendment in XahauSource.Current.Amendments)
        {
            AmendmentEntry entry = AmendmentClasses.Find(amendment.Id);
            Assert.IsNotNull(entry, amendment.Name);
            Assert.AreEqual(amendment.Name, entry.Name);
            Assert.AreEqual(amendment.Retired, entry.Retired, amendment.Name);
        }
    }

    [TestMethod]
    public void TestUAReasonOfItsOwn_IsWhereTheSourcesAsk()
    {
        foreach (Listed listed in Json())
        {
            string reason = AmendmentClasses.Named(listed.Name).Reason;
            Assert.IsFalse(string.IsNullOrWhiteSpace(reason), listed.Name);
            bool reasoned = listed.AskedIn.Count > 0 || ReasonedThoughNotAsked.Contains(listed.Name, StringComparer.Ordinal);
            Assert.AreEqual(reasoned, reason != AmendmentClasses.NotAskedReason, $"{listed.Name}: {string.Join(", ", listed.AskedIn)}");
        }
    }

    [TestMethod]
    public void TestUTheNetworkAsItIs_IsNotRefused()
    {
        HashSet<string> enabled = XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id)
            .ToHashSet(StringComparer.Ordinal);

        Assert.AreEqual(string.Empty, string.Join(", ", AmendmentClasses.All
            .Where(a => a.Class == AmendmentClass.Unsupported && enabled.Contains(a.Id)).Select(a => a.Name)));
        Assert.AreEqual(string.Empty, string.Join(", ", AmendmentClasses.All
            .Where(a => a.Class == AmendmentClass.AssumedOn && !a.Retired && !enabled.Contains(a.Id)).Select(a => a.Name)));
    }

    [TestMethod]
    public void TestUTheClasses_AreThoseDecided()
    {
        string Names(AmendmentClass amendmentClass) => string.Join(" ", AmendmentClasses.All
            .Where(a => a.Class == amendmentClass).Select(a => a.Name).Order(StringComparer.Ordinal));

        Assert.AreEqual(
            "DeletableAccounts PaychanAndEscrowForTokens XahauGenesis fixFillOrKill fixReducedOffersV2 fixUniversalNumber",
            Names(AmendmentClass.Rule));
        Assert.AreEqual(
            "DepositAuth DepositPreauth Flow FlowCross FlowSortStrands Hooks IOUIssuerWeakTSH ImmediateOfferKilled TickSize TicketBatch XRPFees "
            + "fix1373 fix1515 fix1578 fix1781 fixQualityUpperBound fixReducedOffersV1 fixRmSmallIncreasedQOffers fixSTAmountCanonicalize",
            Names(AmendmentClass.AssumedOn));
        Assert.AreEqual("AMM OwnerPaysFee", Names(AmendmentClass.Unsupported));
    }
}
