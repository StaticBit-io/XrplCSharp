using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Text.Json;

using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests.Pair
{
    /// <summary>A wallet of two keys that do not belong together is not made.</summary>
    [TestClass]
    public class TestUWalletPair
    {
        private static readonly XrplWallet Secp = XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSxW");
        private static readonly XrplWallet OtherSecp = XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSxW", algorithm: "ed25519");
        private static readonly XrplWallet Ed = XrplWallet.FromSeed("sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1");
        private static readonly XrplWallet OtherEd = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");
        private const string Master = "rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93";

        [TestMethod]
        public void TwoKeysThatDoNotBelongTogetherAreRefused()
        {
            foreach ((string publicKey, string privateKey) in new[]
            {
                (Secp.PublicKey, Ed.PrivateKey),
                (Ed.PublicKey, Secp.PrivateKey),
                (Ed.PublicKey, OtherEd.PrivateKey),
                (Secp.PublicKey, OtherSecp.PrivateKey),
                // Nobody has the private key of this one, so what is sent to its address stays there.
                ("0102", Secp.PrivateKey),
            })
            {
                ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => new XrplWallet(publicKey, privateKey));
                Assert.DoesNotContain(privateKey, error.ToString(), "No secret in the message.");
                Assert.ThrowsExactly<ArgumentException>(() => new XrplWallet(publicKey, privateKey, Master));
            }
        }

        [TestMethod]
        public void APairIsTakenInEveryFormItCanBeWritten()
        {
            Assert.AreEqual(Secp.ClassicAddress, new XrplWallet(Secp.PublicKey.ToLowerInvariant(), Secp.PrivateKey.ToLowerInvariant()).ClassicAddress);
            Assert.AreEqual(Secp.ClassicAddress, new XrplWallet(Secp.PublicKey, Secp.PrivateKey.Substring(2)).ClassicAddress);
            Assert.AreEqual(Ed.ClassicAddress, new XrplWallet(Ed.PublicKey, Ed.PrivateKey).ClassicAddress);
            Assert.AreEqual(Master, new XrplWallet(Ed.PublicKey, Ed.PrivateKey, Master).ClassicAddress);
        }

        /// <summary>An Ed25519 key without its prefix is read as a secp256k1 one, so the message says what is missing.</summary>
        [TestMethod]
        public void AnEd25519PrivateKeyWithoutItsPrefixIsToldSo()
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(
                () => new XrplWallet(Ed.PublicKey, Ed.PrivateKey.Substring(2)));
            ArgumentException other = Assert.ThrowsExactly<ArgumentException>(
                () => new XrplWallet(Secp.PublicKey, Ed.PrivateKey));

            Assert.Contains("prefix ED", error.Message);
            Assert.DoesNotContain("prefix ED", other.Message);
        }

        /// <summary>Without two keys there is nothing to compare.</summary>
        [TestMethod]
        public void AWalletWithoutAPrivateKeyIsStillMade()
        {
            Assert.AreEqual(Secp.ClassicAddress, new XrplWallet(Secp.PublicKey, null).ClassicAddress);
            Assert.AreEqual(Secp.ClassicAddress, new XrplWallet(Secp.PublicKey, "").ClassicAddress);
            Assert.AreEqual(Master, new XrplWallet(null, null, Master).ClassicAddress);
        }
    }
}
