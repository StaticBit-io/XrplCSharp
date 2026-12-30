using System;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

namespace Xahau.Tests
{
    /// <summary>The image of the stand holds the release the library was made for.</summary>
    [TestClass]
    public class TestUStandImage
    {
        [TestMethod]
        public void TestUDockerfile_PinsTheReleaseOfSourceJson()
        {
            Assert.AreEqual(XahauSource.Current.Release, Argument("XAHAUD_RELEASE"));
            Assert.AreEqual(XahauSource.Current.BinarySha256, Argument("XAHAUD_SHA256"));
        }

        private static string Argument(string name)
        {
            string prefix = $"ARG {name}=";
            return File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Dockerfile.xahaud"))
                .Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        }
    }
}
