using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests
{
    /// <summary>The code in the README and in the guide of quotes is the code that is compiled.</summary>
    [TestClass]
    public class TestUReadme
    {
        [TestMethod]
        public void TestUXahauSamples_AreThoseOfReadmeSamples()
        {
            string readme = Read("README.md");
            string section = readme.Split("\n## Xahau\n")[1].Split("\n## ")[0];
            List<string> blocks = Blocks(section);
            Assert.AreEqual(3, blocks.Count);

            AssertCompiled(blocks, "ReadmeSamples.cs.txt");
        }

        [TestMethod]
        public void TestUQuoteSamples_AreThoseOfTheGuideAndOfItsTranslation()
        {
            List<string> english = Blocks(Read("Xahau-Quotes-Guide.md"));
            AssertCompiled(english, "QuoteSamples.cs.txt");
            CollectionAssert.AreEqual(english, Blocks(Read("Xahau-Quotes-Guide.ru.md")));

            // Each program of the samples is in the guide.
            string guide = string.Join('\n', english.SelectMany(Lines));
            foreach (Match method in Regex.Matches(Read("QuoteSamples.cs.txt"), @"internal static [^=;]*? (\w+Async|RecordsIn|Bought)\("))
                StringAssert.Contains(guide, method.Groups[1].Value + "(");
        }

        private static List<string> Blocks(string text)
            => Regex.Matches(text, "```csharp\n(.*?)```", RegexOptions.Singleline)
                .Select(match => match.Groups[1].Value)
                .ToList();

        private static void AssertCompiled(List<string> blocks, string file)
        {
            string[] compiled = Lines(Read(file));
            string code = string.Join('\n', compiled);
            foreach (string block in blocks)
            {
                List<string> lines = new();
                foreach (string line in Lines(block))
                {
                    if (Regex.IsMatch(line, @"^using [A-Za-z0-9_.]+;$"))
                        CollectionAssert.Contains(compiled, line);
                    else
                        lines.Add(line);
                }
                StringAssert.Contains(code, string.Join('\n', lines).Trim('\n'));
            }
        }

        private static string Read(string name)
            => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Readme", name)).Replace("\r\n", "\n");

        // Without the indentation, which differs.
        private static string[] Lines(string text) => text.Split('\n').Select(line => line.Trim()).ToArray();
    }
}
