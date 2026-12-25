using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests
{
    /// <summary>
    /// The script that lists the RPC methods of xahaud for .ci-config/check-rpc-methods.sh, on an excerpt
    /// of the sources. A method it misses would never be reported as absent from the library.
    /// </summary>
    [TestClass]
    public class TestURpcMethodExtractor
    {
        private const string Handler = "src/xrpld/rpc/detail/Handler.cpp";
        private const string Version = "src/xrpld/rpc/handlers/Version.h";

        private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Rpc");

        [TestMethod]
        public async Task TestUExtractor_ListsTheTableAndTheTemplateHandlers()
        {
            (int exitCode, string output, string error) = await Extract(Fixture);

            Assert.AreEqual(0, exitCode, error);
            CollectionAssert.AreEqual(
                new[]
                {
                    "account_info USER", "account_currencies USER", "hook_validate USER", "ledger_accept ADMIN",
                    "ledger_header USER", "ping USER", "subscribe USER", "ledger USER", "version USER",
                },
                output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        [TestMethod]
        [DataRow(Handler, "{\"ping\", byRef(&doPing)", "{\"ping\", byValue(&doPing)", "ping")]
        [DataRow(Handler, "{\"ping\", byRef(&doPing), Role::USER, NO_CONDITION},",
            "MAKE_HANDLER(ping),", "MAKE_HANDLER")]
        [DataRow(Handler, "addHandler<VersionHandler>();", "addHandler<VersionHandler>(2);", "addHandler")]
        [DataRow(Handler, "addHandler<VersionHandler>();", "table_.emplace(\"extra\", extra);", "table_")]
        [DataRow(Handler, "#include <xrpld/rpc/handlers/Version.h>", "", "VersionHandler")]
        [DataRow(Version, "name = \"version\"", "name = kVersion", "VersionHandler")]
        [DataRow(Handler, "addHandler<VersionHandler>();", "addHandler<VersionHandler>();\n        table_.insert({extra.name_, extra});", "table_")]
        [DataRow(Handler, "class HandlerTable", "Handler const moreHandlers[]{\n    {\"extra\", byRef(&doExtra), Role::USER, NO_CONDITION},\n};\n\nclass HandlerTable", "moreHandlers")]
        [DataRow(Handler, "class HandlerTable", "static const Handler extraHandlers [] = {};\nclass HandlerTable", "extraHandlers")]
        [DataRow(Handler, "class HandlerTable", "constexpr RPC::Handler const rest[2]{};\nclass HandlerTable", "rest")]
        [DataRow(Handler, "class HandlerTable", "std::array<Handler, 1> const more{};\nclass HandlerTable", "std::array")]
        public async Task TestUExtractor_RefusesWhatItDoesNotUnderstand(
            string file, string line, string changed, string named)
        {
            string copy = Directory.CreateTempSubdirectory("xahaud-rpc-").FullName;
            try
            {
                foreach (string source in Directory.EnumerateFiles(Fixture, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(copy, Path.GetRelativePath(Fixture, source));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target);
                }

                string path = Path.Combine(copy, file);
                string text = File.ReadAllText(path);
                StringAssert.Contains(text, line);
                File.WriteAllText(path, text.Replace(line, changed, StringComparison.Ordinal));

                (int exitCode, _, string error) = await Extract(copy);

                Assert.AreEqual(2, exitCode, error);
                StringAssert.Contains(error, named);
            }
            finally
            {
                Directory.Delete(copy, recursive: true);
            }
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("<!DOCTYPE html>\n<html><body>404: Not Found</body></html>\n")]
        public async Task TestUExtractor_RefusesAFileThatIsNotTheSource(string content)
        {
            string copy = Directory.CreateTempSubdirectory("xahaud-rpc-").FullName;
            try
            {
                string path = Path.Combine(copy, Handler);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);

                (int exitCode, _, string error) = await Extract(copy);

                Assert.AreEqual(2, exitCode, error);
                StringAssert.Contains(error, "handlerArray");
            }
            finally
            {
                Directory.Delete(copy, recursive: true);
            }
        }

        private static async Task<(int ExitCode, string Output, string Error)> Extract(string sources)
        {
            ProcessStartInfo start = new ProcessStartInfo(Bash())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "xahaud-rpc-methods.sh").Replace('\\', '/'));
            start.ArgumentList.Add(sources.Replace('\\', '/'));

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, await output, await error);
        }

        /// <summary>On Windows a bare "bash" starts the one of WSL in System32, so Git's is found next to git.</summary>
        private static string Bash()
        {
            if (!OperatingSystem.IsWindows())
                return "bash";

            return Environment.GetEnvironmentVariable("PATH")!
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(directory => File.Exists(Path.Combine(directory, "git.exe")))
                .SelectMany(directory => new[]
                {
                    Path.Combine(directory, "..", "bin", "bash.exe"),
                    Path.Combine(directory, "..", "..", "bin", "bash.exe"),
                })
                .FirstOrDefault(File.Exists)
                ?? throw new InvalidOperationException("Git Bash was not found next to a git.exe on PATH.");
        }
    }
}
