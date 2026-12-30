using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using XahauReplayTool;

namespace Xahau.Engine.Tests;

/// <summary>
/// The sample of the replay run of <c>Tools/XahauReplay</c>: past offers and payments of mainnet, each loaded from the
/// recorded answers of the node, quoted and compared with the ledger by the code of the tool. No node is asked.
/// </summary>
[TestClass]
public class TestUReplaySample
{
    private const int CaseCount = 60;

    // XAH and owner count of an uncertain account are not compared, and a difference under a reservation is no fault
    // of the run: more of either would hide a change of the engine. These are the only cases that have them.
    private static readonly HashSet<string> NotFullyCompared = new(StringComparer.OrdinalIgnoreCase)
    {
        "1B80A7C411D3EF678CA06CFE8F1E9BA718AFB00FC602CD2E495FDBE6AC7864D1",
        "23DF2E91DDAFFCF749B766AD005F32702075C31E692430B486CD5490B59280F6",
        "3F741AD544A18488952A5F51AE9F14EA81197D354625F06188F500F124FC66C8",
    };

    // The classes and codes of tec that the sample has to hold, with how many cases of each at least: three, or all
    // that the run compared where that is fewer. No compared case had a locked balance or a ticket.
    private static readonly (string Class, int Least)[] Required =
    {
        (Classes.Several, 3),
        (Classes.Eight, 3),
        (Classes.PaymentThroughBook, 3),
        (Classes.TokenForToken, 3),
        (Classes.TwoBooks, 3),
        (Classes.XrpToken, 3),
        (Classes.Removed, 3),
        (Classes.TwoPrices, 3),
        (Classes.One, 3),
        (Classes.Placed, 3),
        (Classes.Cancels, 2),
        (Classes.Tec + "tecINSUF_RESERVE_OFFER", 3),
        (Classes.Tec + "tecUNFUNDED_OFFER", 3),
        (Classes.Tec + "tecPATH_PARTIAL", 3),
        (Classes.Tec + "tecKILLED", 3),
        (Classes.Tec + "tecPATH_DRY", 3),
        (Classes.Tec + "tecNO_ISSUER", 1),
    };

    [TestMethod]
    public async Task EveryCaseOfTheSampleIsQuotedAsTheLedgerDidIt()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Replay");
        ReplayPlan plan = ReplayPlan.FromJson(await File.ReadAllTextAsync(Path.Combine(folder, "plan.json")));
        Assert.AreEqual(CaseCount, plan.Cases.Count);

        string report = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        IReadOnlyList<Outcome> outcomes;
        try
        {
            // Without a node, an answer that was not recorded fails its case.
            await Replay.RunAsync(new AnswerStore(folder, null), plan, report, CancellationToken.None);
            outcomes = Replay.OutcomesOf(report, plan);
        }
        finally
        {
            File.Delete(report);
        }

        List<string> others = outcomes
            .Where(one => one.Kind != Kinds.Equal)
            .Select(one => $"{one.Hash}: {one.Kind} {one.Reason} {one.Detail} {string.Join("; ", one.Differences)}")
            .ToList();
        Assert.AreEqual(0, others.Count, string.Join(Environment.NewLine, others));
        Assert.AreEqual(CaseCount, outcomes.Count);

        List<string> unexpected = outcomes
            .Where(one => (one.Reservations.Count > 0 || one.Uncertain.Count > 0) && !NotFullyCompared.Contains(one.Hash))
            .Select(one => $"{one.Hash}: {string.Join("; ", one.Reservations)} uncertain: {string.Join(' ', one.Uncertain)}")
            .ToList();
        Assert.AreEqual(0, unexpected.Count, string.Join(Environment.NewLine, unexpected));

        // The two cases of the sample that take the most offers of one book: 277 and 252.
        Assert.IsTrue(outcomes.Count(one => one.Depth >= 252) >= 2, "The cases with the deepest books are not in the sample.");

        foreach ((string name, int least) in Required)
        {
            int count = outcomes.Count(one => one.Classes.Contains(name));
            Assert.IsTrue(count >= least, $"{name}: {count} cases, at least {least} are needed.");
        }
    }
}
