using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests.Integration
{
    [TestClass]
    public class TestITemporaryRedProof
    {
        [TestMethod]
        public void TestIFails() => Assert.Fail("temporary proof that the job turns red");

        [TestMethod]
        public void TestIInconclusive() => Assert.Inconclusive("temporary proof that an unlisted one is reported");
    }
}
