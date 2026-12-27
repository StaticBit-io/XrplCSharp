using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    /// <summary><c>Xahau/Protocol/amendments.json</c> and the tool that makes it.</summary>
    [TestClass]
    public class TestUAmendmentTable
    {
        private static string Macro() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "xahaud", "features.macro"));

        [TestMethod]
        public void TestUAmendmentsJson_DeclaresWhatTheCopyOfTheMacroDeclares()
        {
            JsonArray listed = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "amendments.json")))!
                ["amendments"]!.AsArray();

            CollectionAssert.AreEqual(
                AmendmentTable.Declarations(Macro()).Select(a => $"{a.Name} {a.Id} {a.Supported} {a.Retired}").ToArray(),
                listed.Select(a => $"{a!["name"]} {a["id"]} {a["supported"]!.GetValue<bool>()} {a["retired"]!.GetValue<bool>()}")
                    .ToArray(),
                "Run Tools/XahauProtocol table.");
        }

        [TestMethod]
        public void TestUIds_AreThoseOfTheNode()
        {
            Dictionary<string, string> ids = AmendmentTable.Declarations(Macro()).ToDictionary(a => a.Name, a => a.Id);

            foreach (XahauAmendment amendment in XahauSource.Current.Amendments)
                Assert.AreEqual(amendment.Id, ids[amendment.Name], amendment.Name);
        }

        [TestMethod]
        public void TestUDeclarations_RefuseAMacroOfANewKind()
            => Assert.ThrowsExactly<InvalidOperationException>(
                () => AmendmentTable.Declarations("XRPL_RETIRE(fix1)\nXRPL_RETIRE_FIX(Other)\n"));

        [TestMethod]
        public void TestUAsked_CountsEveryWordThatNamesAnAmendment_CommentsAside()
        {
            IReadOnlyList<DeclaredAmendment> declared = AmendmentTable.Declarations("""
                XRPL_FEATURE(AMM,   Supported::no,  VoteBehavior::DefaultNo)
                XRPL_FEATURE(Gone,  Supported::yes, VoteBehavior::DefaultNo)
                XRPL_FIX    (1515,  Supported::yes, VoteBehavior::DefaultYes)
                XRPL_FIX    (Named, Supported::yes, VoteBehavior::DefaultYes)
                XRPL_RETIRE(Escrow)
                """);

            CollectionAssert.AreEquivalent(
                new[] { "AMM", "fix1515", "fixNamed" },
                AmendmentTable.Asked("""
                    // view.rules().enabled(featureGone);
                    /* rules.enabled(featureGone) */
                    bool a = rules.enabled(featureAMM) && rules->enabled(
                        fix1515);  // enabled(featureGone)
                    if (feature == fixNamed || featureEscrow || featureAMMs || AMM) {}
                    """, declared).ToArray());
        }

        [TestMethod]
        public async Task TestUSource_IsAskedForAgainAfterAPassingFailure()
        {
            Flaky handler = new Flaky(HttpStatusCode.ServiceUnavailable, failures: 2);
            using HttpClient http = new HttpClient(handler);
            ReleaseClient github = new ReleaseClient(http, retryDelay: TimeSpan.Zero);

            Assert.AreEqual("the file", await github.SourceAsync("abc", "a.cpp", CancellationToken.None));
            Assert.AreEqual(3, handler.Calls);
        }

        [TestMethod]
        public async Task TestUSource_ReportsAFailureThatStays()
        {
            foreach ((HttpStatusCode status, int calls) in new[] { (HttpStatusCode.BadGateway, 4), (HttpStatusCode.NotFound, 1) })
            {
                Flaky handler = new Flaky(status, failures: int.MaxValue);
                using HttpClient http = new HttpClient(handler);
                ReleaseClient github = new ReleaseClient(http, retryDelay: TimeSpan.Zero);

                await Assert.ThrowsExactlyAsync<HttpRequestException>(
                    () => github.SourceAsync("abc", "a.cpp", CancellationToken.None));
                Assert.AreEqual(calls, handler.Calls, status.ToString());
            }
        }

        private sealed class Flaky(HttpStatusCode status, int failures) : HttpMessageHandler
        {
            internal int Calls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(++Calls > failures
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("the file") }
                    : new HttpResponseMessage(status));
        }
    }
}
