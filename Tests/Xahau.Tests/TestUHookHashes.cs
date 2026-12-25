using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Hooks;

namespace Xahau.Tests
{
    /// <summary>The hash of hook code and the namespace.</summary>
    [TestClass]
    public class TestUHookHashes
    {
        /// <summary>
        /// The first half of SHA-512 of the three bytes "abc". The stand says in <c>TestISetHook</c> that this is how the node
        /// hashes code, without a prefix.
        /// </summary>
        [TestMethod]
        public void TestUOfCode_IsSha512HalfWithoutAPrefix()
            => Assert.AreEqual(
                "DDAF35A193617ABACC417349AE20413112E6FA4E89A97EA20A9EEEE64B55D39A",
                HookHashes.OfCode("abc"u8.ToArray()));

        [TestMethod]
        public void TestUOfCode_RefusesNoCode()
        {
            Assert.ThrowsExactly<ArgumentException>(() => HookHashes.OfCode(Array.Empty<byte>()));
            Assert.ThrowsExactly<ArgumentNullException>(() => HookHashes.OfCode(null!));
        }

        /// <summary>SHA-256 of the text, as <c>hex_namespace</c> of <c>hooks-toolkit-py</c> makes it.</summary>
        [TestMethod]
        public void TestUNamespaceFromText_IsSha256OfItsUtf8Bytes()
        {
            Assert.AreEqual(
                "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD",
                HookNamespace.FromTextSha256("abc").ToString());
            Assert.AreNotEqual(HookNamespace.FromTextSha256("abc"), HookNamespace.FromTextSha256("Abc"));
            Assert.ThrowsExactly<ArgumentException>(() => HookNamespace.FromTextSha256("\uD800"));
        }

        [TestMethod]
        public void TestUNamespace_HasThirtyTwoBytesAsTheyAre()
        {
            byte[] bytes = new byte[32];
            bytes[31] = 0xAB;
            HookNamespace made = HookNamespace.FromBytes(bytes);

            Assert.AreEqual(new string('0', 62) + "AB", made.ToString());
            Assert.AreEqual(made, HookNamespace.Parse(made.ToString().ToLowerInvariant()));
            Assert.ThrowsExactly<ArgumentException>(() => HookNamespace.FromBytes(new byte[31]));
            Assert.ThrowsExactly<ArgumentException>(() => HookNamespace.FromBytes(new byte[33]));
            Assert.ThrowsExactly<ArgumentException>(() => HookNamespace.Parse("AB"));
        }
    }
}
