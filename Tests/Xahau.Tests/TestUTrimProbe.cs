using System;
using System.IO;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Tests.Integration;

namespace Xahau.Tests
{
    /// <summary>An experiment for one run, removed after it: what a trimmed application can do.</summary>
    [TestClass]
    public class TestUTrimProbe
    {
        [TestMethod]
        [DataRow("full")]
        [DataRow("partial")]
        public async Task TestUTrimmed(string mode)
        {
            string root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "XrplCSharp.sln")))
                root = Path.GetDirectoryName(root)!;
            string probe = Directory.CreateTempSubdirectory("trim").FullName;
            File.WriteAllText(Path.Combine(probe, "Probe.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable>
                    <PublishTrimmed>true</PublishTrimmed><TrimMode>{mode}</TrimMode><RuntimeIdentifier>linux-x64</RuntimeIdentifier>
                    <SelfContained>true</SelfContained><TrimmerSingleWarn>false</TrimmerSingleWarn>
                  </PropertyGroup>
                  <ItemGroup><ProjectReference Include="{root}/Xahau/Xahau.csproj" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(probe, "Program.cs"), """
                using System;
                using Xahau.Client;
                using Xahau.Models.Common;
                using Xahau.Models.Transactions;
                using Xahau.Wallet;
                using Xrpl.Core;
                LedgerKey key = LedgerKey.FromEntropy(new byte[16], "ed25519");
                Payment payment = new()
                {
                    Account = key.DerivedAddress, Destination = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh", Amount = XahauAmount.Native(5),
                    NetworkId = 21337, Sequence = 1, Fee = XahauAmount.Native(10), Memos = [new Memo { MemoData = "AB" }],
                };
                void Step(string name, Func<string> run)
                {
                    try { Console.WriteLine($"TRIM {name}: {run()}"); }
                    catch (Exception e) { Console.WriteLine($"TRIM {name}: {e.GetType().Name} {e.Message} / {e.InnerException?.Message}"); }
                }
                Step("json", () => payment.ToString());
                Step("sign", () => new XahauWallet(key, XahauNetwork.Mainnet).Sign(payment).Hash);
                """);
            (int code, string output, string error) = await XahauStand.RunAsync(
                "dotnet", ["publish", probe, "-c", "Release", "-o", Path.Combine(probe, "out")], TimeSpan.FromMinutes(8));
            string ran = code != 0
                ? output[^Math.Min(output.Length, 3000)..]
                : (await XahauStand.RunAsync(Path.Combine(probe, "out", "Probe"), [], TimeSpan.FromMinutes(1))).Output;
            Assert.Fail($"mode {mode}, publish {code}\n{ran}\n{error}");
        }
    }
}
