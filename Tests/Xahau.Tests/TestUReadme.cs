using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests
{
    /// <summary>The code in the README is the code that is compiled.</summary>
    [TestClass]
    public class TestUReadme
    {
        [TestMethod]
        public void TestUXahauSamples_AreThoseOfReadmeSamples()
        {
            string readme = Read("README.md");
            string section = readme.Split("\n## Xahau\n")[1].Split("\n## ")[0];
            List<string> blocks = Regex.Matches(section, "```csharp\n(.*?)```", RegexOptions.Singleline)
                .Select(match => match.Groups[1].Value)
                .ToList();
            Assert.AreEqual(3, blocks.Count);

            string[] compiled = Lines(Read("ReadmeSamples.cs.txt"));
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
