using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Core;
using Xrpl.Keypairs;
using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests
{
    /// <summary>
    /// <see cref="LedgerKey"/> gives the keys of <see cref="XrplWallet"/>, whose values
    /// <c>TestUWalletRecording</c> pins, and shows no secret.
    /// </summary>
    [TestClass]
    public class TestULedgerKey
    {
        private const string Seed = "ssL9dv2W5RK8L3tuzQxYY6EaZhSxW";
        private const string EdSeed = "sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1";
        private const string Master = "rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93";
        private const string Bip39 = "assault rare scout seed design extend noble drink talk control guitar quote";
        private const string Rfc1751 = "CAB BETH HANK BIRD MEND SIGN GILD ANY KERN HYDE CHAT STUB";
        private const string Numbers = "556863 404730 402495 038856 113360 465825 112585 283320";
        private const string Text = "  Random TEXT\r\nfor \t a new w\u00c4llet ";

        private static readonly byte[] Entropy = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();
        private static readonly byte[] Message = Encoding.UTF8.GetBytes("a message");

        private static readonly Dictionary<string, (Func<XrplWallet> Wallet, Func<LedgerKey> Key)> Sources = new()
        {
            ["seed"] = (() => XrplWallet.FromSeed(Seed), () => LedgerKey.FromSeed(Seed)),
            ["seed ed25519"] = (() => XrplWallet.FromSeed(EdSeed), () => LedgerKey.FromSeed(EdSeed)),
            ["seed as ed25519"] = (() => XrplWallet.FromSeed(Seed, null, "ed25519"), () => LedgerKey.FromSeed(Seed, "ed25519")),
            ["seed ed25519 as secp256k1"] = (() => XrplWallet.FromSeed(EdSeed, null, "secp256k1"), () => LedgerKey.FromSeed(EdSeed, "secp256k1")),
            ["entropy ed25519"] = (() => XrplWallet.FromEntropy(Entropy, null, "ed25519"), () => LedgerKey.FromEntropy(Entropy, "ed25519")),
            ["entropy secp256k1"] = (() => XrplWallet.FromEntropy(Entropy, null, "secp256k1"), () => LedgerKey.FromEntropy(Entropy, "secp256k1")),
            ["bip39"] = (() => XrplWallet.FromMnemonic(Bip39), () => LedgerKey.FromMnemonic(Bip39)),
            ["bip39 ed25519"] = (() => XrplWallet.FromMnemonic(Bip39, algorithm: "ed25519"), () => LedgerKey.FromMnemonic(Bip39, algorithm: "ed25519")),
            ["bip39 path, passphrase"] = (
                () => XrplWallet.FromMnemonic(Bip39, null, "m/44'/144'/1'/0/7", "bip39", null, "pass"),
                () => LedgerKey.FromMnemonic(Bip39, "m/44'/144'/1'/0/7", "bip39", null, "pass")),
            ["bip39 empty path"] = (() => XrplWallet.FromMnemonic(Bip39, derivationPath: ""), () => LedgerKey.FromMnemonic(Bip39, derivationPath: "")),
            ["rfc1751"] = (() => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751"), () => LedgerKey.FromMnemonic(Rfc1751, encoding: "rfc1751")),
            ["rfc1751 ed25519"] = (
                () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "ed25519"),
                () => LedgerKey.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "ed25519")),
            ["numbers"] = (() => XrplWallet.FromXummNumbers(Numbers.Split(' ')), () => LedgerKey.FromSecretNumbers(Numbers.Split(' '))),
            ["numbers ed25519"] = (
                () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "ed25519"),
                () => LedgerKey.FromSecretNumbers(Numbers.Split(' '), "ed25519")),
            ["secret string"] = (() => XrplWallet.FromSecretString(Numbers), () => LedgerKey.FromSecretString(Numbers)),
            ["secret string ed25519"] = (() => XrplWallet.FromSecretString(Numbers, "ed25519"), () => LedgerKey.FromSecretString(Numbers, "ed25519")),
            ["text"] = (
                () => XrplWallet.FromNormalizedText(Text, algorithm: "ed25519"),
                () => LedgerKey.FromNormalizedText(Text, algorithm: "ed25519")),
            ["text secp256k1, salt, case"] = (
                () => XrplWallet.FromNormalizedText(Text, " salt", false, "secp256k1"),
                () => LedgerKey.FromNormalizedText(Text, " salt", false, "secp256k1")),
            ["text pbkdf2"] = (
                () => XrplWallet.FromNormalizedText(Text, "salt", true, "ed25519", null, TextWalletKdf.Pbkdf2),
                () => LedgerKey.FromNormalizedText(Text, "salt", true, "ed25519", TextWalletKdf.Pbkdf2)),
        };

        private static IEnumerable<object[]> SourceNames => Sources.Keys.Select(name => new object[] { name });

        private static IEnumerable<object[]> Algorithms => new[] { new object[] { "ed25519" }, new object[] { "secp256k1" } };

        [TestMethod]
        [DynamicData(nameof(SourceNames))]
        public void EverySource_GivesTheKeyOfTheWallet(string source)
        {
            XrplWallet wallet = Sources[source].Wallet();
            using LedgerKey key = Sources[source].Key();
            AssertSameKey(wallet, key);

            using LedgerKey fromPrivateKey = LedgerKey.FromPrivateKey(wallet.PrivateKey);
            AssertSameKey(wallet, fromPrivateKey);
            using LedgerKey fromPair = LedgerKey.FromKeyPair(wallet.PublicKey, wallet.PrivateKey);
            AssertSameKey(wallet, fromPair);
            AssertSameKey(wallet, wallet.Key);
        }

        [TestMethod]
        [DynamicData(nameof(Algorithms))]
        public void RandomEntropy_GivesTheKeyOfTheWallet(string algorithm)
        {
            // The key of a LedgerKey is derived without the strings the wallet goes through.
            for (int i = 0; i < 100; i++)
            {
                byte[] entropy = RandomNumberGenerator.GetBytes(16);
                XrplWallet wallet = XrplWallet.FromEntropy(entropy, null, algorithm);
                using LedgerKey fromEntropy = LedgerKey.FromEntropy(entropy, algorithm);
                AssertSameKey(wallet, fromEntropy);
                using LedgerKey fromSeed = LedgerKey.FromSeed(wallet.Seed);
                AssertSameKey(wallet, fromSeed);
            }
        }

        [TestMethod]
        [DataRow("00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F")]
        [DataRow("141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F")]
        [DataRow("0000141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F")]
        [DataRow(" 00141ba006d3363d2fb2785e8df4e44d3a49908780cb4fb51f6d217c08c021429f\n")]
        [DataRow("ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C4D")]
        [DataRow("ed0b6cbac838dfe7f47ea1bd0df00ec282fdf45510c92161072ccfb84035390c4d")]
        [DataRow("ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C")]
        [DataRow("07")]
        public void FromPrivateKey_ReadsEveryFormTheWalletReads(string privateKey)
        {
            XrplWallet wallet = XrplWallet.FromPrivateKey(privateKey);
            using LedgerKey key = LedgerKey.FromPrivateKey(privateKey);
            AssertSameKey(wallet, key);
            AssertSameKey(wallet, wallet.Key);
        }

        [TestMethod]
        public void FromEntropy_LeavesTheArrayOfTheCaller()
        {
            byte[] entropy = (byte[])Entropy.Clone();
            using LedgerKey key = LedgerKey.FromEntropy(entropy);
            CollectionAssert.AreEqual(Entropy, entropy);
        }

        [TestMethod]
        [DoNotParallelize]
        public void DefaultAlgorithm_OfTheWallet_DoesNotReachLedgerKey()
        {
            string saved = XrplWallet.DEFAULT_ALGORITHM;
            try
            {
                XrplWallet.DEFAULT_ALGORITHM = "secp256k1";

                Assert.IsFalse(XrplWallet.FromEntropy(Entropy).PublicKey.StartsWith("ED", StringComparison.Ordinal));
                Assert.IsFalse(XrplWallet.FromNormalizedText(Text).PublicKey.StartsWith("ED", StringComparison.Ordinal));
                Assert.IsTrue(XrplWallet.Generate().PublicKey.StartsWith("ED", StringComparison.Ordinal));

                using LedgerKey fromEntropy = LedgerKey.FromEntropy(Entropy);
                using LedgerKey fromText = LedgerKey.FromNormalizedText(Text);
                using LedgerKey fromNumbers = LedgerKey.FromSecretString(Numbers);
                Assert.AreEqual(XrplWallet.FromEntropy(Entropy, null, "ed25519").PublicKey, fromEntropy.PublicKey);
                Assert.AreEqual(XrplWallet.FromNormalizedText(Text, algorithm: "ed25519").PublicKey, fromText.PublicKey);
                Assert.AreEqual(XrplWallet.FromSecretString(Numbers).PublicKey, fromNumbers.PublicKey);
            }
            finally
            {
                XrplWallet.DEFAULT_ALGORITHM = saved;
            }
        }

        [TestMethod]
        [DynamicData(nameof(SourceNames))]
        public void NoText_ShowsASecret(string source)
        {
            XrplWallet wallet = Sources[source].Wallet();
            using LedgerKey key = Sources[source].Key();
            DerivedKey derived = KeyDerivation.FromPrivateKey(wallet.PrivateKey);

            foreach (object value in new object[] { key, wallet.Key, derived })
            {
                AssertNoSecret(wallet, value.ToString());
                AssertNoSecret(wallet, JsonSerializer.Serialize(value));
                AssertNoSecret(wallet, JsonSerializer.Serialize(value, new JsonSerializerOptions { IncludeFields = true }));
                AssertNoSecret(wallet, Newtonsoft.Json.JsonConvert.SerializeObject(value));
            }

            Assert.AreEqual($"{{\"PublicKey\":\"{key.PublicKey}\",\"DerivedAddress\":\"{key.DerivedAddress}\",\"Algorithm\":\"{key.Algorithm}\"}}", JsonSerializer.Serialize(key));
            Assert.AreEqual(JsonSerializer.Serialize(key), Newtonsoft.Json.JsonConvert.SerializeObject(key));
        }

        [TestMethod]
        public void DerivedKey_WithSeed_ShowsNoSecret()
        {
            DerivedKey derived = KeyDerivation.FromSeed(EdSeed);
            Assert.AreEqual(EdSeed, derived.Seed);
            Assert.AreEqual("ed25519", derived.Algorithm);
            Assert.AreEqual("secp256k1", KeyDerivation.FromSeed(Seed).Algorithm);
            foreach (string text in new[] { derived.ToString(), JsonSerializer.Serialize(derived), Newtonsoft.Json.JsonConvert.SerializeObject(derived) })
            {
                Assert.IsFalse(text.Contains(EdSeed, StringComparison.Ordinal), text);
                Assert.IsFalse(text.Contains(derived.PrivateKey[2..], StringComparison.OrdinalIgnoreCase), text);
            }
        }

        [TestMethod]
        public void Debugger_ShowsNoSecret()
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            // By type, so that a field added later has to be hidden as well.
            MemberInfo[] holders = typeof(LedgerKey).GetFields(instance)
                .Where(f => f.FieldType == typeof(byte[]) || typeof(Delegate).IsAssignableFrom(f.FieldType))
                .Cast<MemberInfo>()
                .Concat(typeof(LedgerKey).GetProperties(instance).Where(p => p.PropertyType == typeof(byte[])))
                .Append(typeof(DerivedKey).GetProperty(nameof(DerivedKey.PrivateKey)))
                .Append(typeof(DerivedKey).GetProperty(nameof(DerivedKey.Seed)))
                .ToArray();
            Assert.AreEqual(5, holders.Length);
            foreach (MemberInfo holder in holders)
            {
                Assert.AreEqual(DebuggerBrowsableState.Never, holder.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State, holder.Name);
            }

            string[] texts = typeof(LedgerKey).GetFields(instance).Where(f => f.FieldType == typeof(string)).Select(f => f.Name).ToArray();
            CollectionAssert.AreEquivalent(new[] { "<PublicKey>k__BackingField", "<DerivedAddress>k__BackingField", "<Algorithm>k__BackingField" }, texts);
        }

        [TestMethod]
        public void WrongInput_ThrowsWithoutRepeatingIt()
        {
            string privateKey = XrplWallet.FromSeed(Seed).PrivateKey;
            string publicKey = XrplWallet.FromSeed(Seed).PublicKey;

            AssertRefused<EncodingFormatException>(Seed[..^1] + "X", s => LedgerKey.FromSeed(s));
            AssertRefused<EncodingFormatException>(Seed + "0", s => LedgerKey.FromSeed(s));
            AssertRefused<EncodingFormatException>("", s => LedgerKey.FromSeed(s));
            AssertRefused<ArgumentNullException>(null, s => LedgerKey.FromSeed(s));
            AssertRefused<ArgumentException>(Seed, s => LedgerKey.FromSeed(s, "ED25519"));

            AssertRefused<FormatException>(privateKey + "z0", s => LedgerKey.FromPrivateKey(s));
            AssertRefused<FormatException>(privateKey[1..], s => LedgerKey.FromPrivateKey(s));
            AssertRefused<ArgumentException>("01" + privateKey[2..], s => LedgerKey.FromPrivateKey(s));
            AssertRefused<ArgumentException>("", s => LedgerKey.FromPrivateKey(s));
            AssertRefused<ArgumentException>(new string('0', 66), s => LedgerKey.FromPrivateKey(s));
            AssertRefused<ArgumentNullException>(null, s => LedgerKey.FromPrivateKey(s));

            AssertRefused<FormatException>(privateKey + "z0", s => LedgerKey.FromKeyPair(publicKey, s));
            AssertRefused<ArgumentException>(new string('0', 66), s => LedgerKey.FromKeyPair(publicKey, s));
            AssertRefused<ArgumentNullException>(null, s => LedgerKey.FromKeyPair(publicKey, s));
            AssertRefused<ArgumentNullException>(privateKey, s => LedgerKey.FromKeyPair(null, s));
            AssertRefused<ArgumentException>(privateKey, s => LedgerKey.FromKeyPair(publicKey[2..], s));
            // The two swapped: the private key stands where the public one belongs.
            AssertRefused<ArgumentException>(privateKey, s => LedgerKey.FromKeyPair(s, publicKey));

            AssertRefused<ValidationException>(Bip39 + " quote", s => LedgerKey.FromMnemonic(s));
            AssertRefused<ArgumentNullException>(null, s => LedgerKey.FromMnemonic(s));
            AssertRefused<ArgumentException>(Rfc1751.Replace("STUB", "NOTAWORD", StringComparison.Ordinal), s => LedgerKey.FromMnemonic(s, encoding: "rfc1751"));
            AssertRefused<FormatException>(Bip39, s => LedgerKey.FromMnemonic(s, "m/foo"));
            AssertRefused<ArgumentException>(Rfc1751, s => LedgerKey.FromMnemonic(s, encoding: "rfc1751", algorithm: "foo"));

            AssertRefused<ArgumentException>(Numbers.Replace("556863", "556862", StringComparison.Ordinal), s => LedgerKey.FromSecretString(s));
            AssertRefused<ArgumentException>(Numbers, s => LedgerKey.FromSecretString(s, null));
            AssertRefused<ArgumentException>(Numbers[7..], s => LedgerKey.FromSecretNumbers(s.Split(' ')));

            AssertRefused<ArgumentNullException>(null, s => LedgerKey.FromNormalizedText(s));
            AssertRefused<ArgumentOutOfRangeException>("some text", s => LedgerKey.FromNormalizedText(s, kdf: (TextWalletKdf)7));
            AssertRefused<ArgumentException>("some text", s => LedgerKey.FromNormalizedText(s, algorithm: "foo"));

            Assert.ThrowsExactly<ArgumentNullException>(() => LedgerKey.FromEntropy(null));
            Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.FromEntropy(new byte[15]));
            Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.FromEntropy(Entropy, "foo"));
        }

        [TestMethod]
        public void Rfc1751_ParityError_IsAnArgumentException()
        {
            string phrase = Rfc1751.Replace("SIGN", "SILK", StringComparison.Ordinal);
            ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.FromMnemonic(phrase, encoding: "rfc1751"));
            Assert.AreEqual("mnemonic", exception.ParamName);
            Assert.AreEqual(typeof(Exception), exception.InnerException?.GetType());
            Assert.AreEqual("Parity error in words 1-6.", exception.InnerException.Message);
            AssertNamesNoWord(phrase, exception);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(6)]
        [DataRow(7)]
        [DataRow(8)]
        [DataRow(9)]
        [DataRow(10)]
        [DataRow(11)]
        [DataRow(13)]
        [DataRow(18)]
        public void Rfc1751_AnotherWordCount_IsRefused(int count)
        {
            string[] words = Rfc1751.Split(' ');
            string phrase = string.Join(' ', words.Concat(words).Take(count));
            ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.FromMnemonic(phrase, encoding: "rfc1751"));
            Assert.IsTrue(exception.Message.StartsWith($"An RFC 1751 phrase has 12 words, not {count}.", StringComparison.Ordinal), exception.Message);
            AssertNamesNoWord(phrase, exception);
        }

        [TestMethod]
        public void Rfc1751_Whitespace_DoesNotCount()
        {
            XrplWallet wallet = XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751");
            foreach (string phrase in new[]
            {
                Rfc1751.Replace(" ", "  ", StringComparison.Ordinal),
                "\r\n " + Rfc1751 + " \n",
                Rfc1751.Replace(" GILD", "\r\nGILD", StringComparison.Ordinal),
                Rfc1751.Replace(' ', '\t'),
            })
            {
                using LedgerKey key = LedgerKey.FromMnemonic(phrase, encoding: "rfc1751");
                AssertSameKey(wallet, key);
            }
        }

        [TestMethod]
        [DynamicData(nameof(Algorithms))]
        public void Dispose_ErasesTheKey_AndSignThrows(string algorithm)
        {
            XrplWallet wallet = XrplWallet.FromEntropy(Entropy, null, algorithm);
            LedgerKey key = LedgerKey.FromEntropy(Entropy, algorithm);
            byte[] buffer = key.KeyArray;
            CollectionAssert.AreEqual(wallet.PrivateKey.FromHex(), buffer);

            // Pinned: compaction would otherwise leave copies behind that Dispose cannot reach.
            IntPtr before = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
            Assert.AreEqual(GC.MaxGeneration, GC.GetGeneration(buffer));
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            Assert.AreEqual(before, Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0));

            byte[] signature = key.Sign(Message);
            key.Dispose();
            key.Dispose();

            CollectionAssert.AreEqual(new byte[33], buffer);
            Assert.ThrowsExactly<ObjectDisposedException>(() => key.Sign(Message));
            Assert.AreEqual(wallet.PublicKey, key.PublicKey);
            Assert.AreEqual(wallet.ClassicAddress, key.DerivedAddress);
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Message, signature));
        }

        [TestMethod]
        [DynamicData(nameof(Algorithms))]
        public async Task Sign_FromSeveralThreads_WhileAnotherDisposes(string algorithm)
        {
            // Both algorithms are deterministic, so a signature made with a half-erased key would differ.
            for (int round = 0; round < 20; round++)
            {
                LedgerKey key = LedgerKey.FromEntropy(Entropy, algorithm);
                byte[] expected = key.Sign(Message);
                using CountdownEvent signing = new CountdownEvent(4);

                Task[] signers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
                    () =>
                    {
                        CollectionAssert.AreEqual(expected, key.Sign(Message));
                        signing.Signal();
                        try
                        {
                            while (true)
                            {
                                CollectionAssert.AreEqual(expected, key.Sign(Message));
                            }
                        }
                        catch (ObjectDisposedException)
                        {
                            // The only other outcome.
                        }
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default)).ToArray();

                Assert.IsTrue(signing.Wait(TimeSpan.FromSeconds(30)));
                key.Dispose();
                CollectionAssert.AreEqual(new byte[33], key.KeyArray);
                await Task.WhenAll(signers).WaitAsync(TimeSpan.FromSeconds(30));
            }
        }

        /// <summary>Both keys of an Ed25519 pair begin with ED, so only the comparison tells them apart.</summary>
        [TestMethod]
        public void FromKeyPair_RefusesTwoThatDoNotBelongTogether()
        {
            XrplWallet one = XrplWallet.FromSeed(Seed);
            XrplWallet other = XrplWallet.FromSeed(EdSeed);

            AssertRefused<ArgumentException>(other.PrivateKey, s => LedgerKey.FromKeyPair(s, other.PublicKey));
            AssertRefused<ArgumentException>(other.PrivateKey, s => LedgerKey.FromKeyPair(one.PublicKey, s));
            AssertRefused<ArgumentException>(one.PrivateKey, s => LedgerKey.FromKeyPair(other.PublicKey, s));
            foreach (XrplWallet wallet in new[] { one, other })
            {
                using LedgerKey key = LedgerKey.FromKeyPair(wallet.PublicKey.ToLowerInvariant(), wallet.PrivateKey);
                Assert.AreEqual(wallet.ClassicAddress, key.DerivedAddress);
            }
        }

        [TestMethod]
        public void XrplWallet_StillTakesAPairThatDoesNotMatch()
        {
            XrplWallet one = XrplWallet.FromSeed(Seed);
            XrplWallet other = XrplWallet.FromSeed(EdSeed);

            Assert.AreEqual(one.PublicKey, new XrplWallet(one.PublicKey, other.PrivateKey).Key.PublicKey);
        }

        [TestMethod]
        public void FromUncheckedKeyPair_DoesNotCompareTheTwo()
        {
            XrplWallet one = XrplWallet.FromSeed(Seed);
            XrplWallet other = XrplWallet.FromSeed(EdSeed);
            using LedgerKey key = LedgerKey.FromUncheckedKeyPair(one.PublicKey, other.PrivateKey);

            Assert.AreEqual(one.PublicKey, key.PublicKey);
            Assert.AreEqual(one.ClassicAddress, key.DerivedAddress);
            byte[] signature = key.Sign(Message);
            Assert.IsFalse(LedgerKey.Verify(one.PublicKey, Message, signature));
            Assert.IsTrue(LedgerKey.Verify(other.PublicKey, Message, signature));
        }

        [TestMethod]
        [DynamicData(nameof(Algorithms))]
        public void ExternalSigner_GetsTheMessage(string algorithm)
        {
            XrplWallet wallet = XrplWallet.FromEntropy(Entropy, null, algorithm);
            LedgerKey key = LedgerKey.FromExternalSigner(wallet.PublicKey, message => XrplKeypairs.Sign(message, wallet.PrivateKey).FromHex());

            Assert.AreEqual(wallet.ClassicAddress, key.DerivedAddress);
            Assert.IsNull(key.KeyArray);
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Message, key.Sign(Message)));
            AssertNoSecret(wallet, Newtonsoft.Json.JsonConvert.SerializeObject(key) + JsonSerializer.Serialize(key) + key);

            key.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => key.Sign(Message));
        }

        [TestMethod]
        public void ExternalSigner_GetsACopyOfTheMessage()
        {
            byte[] message = (byte[])Message.Clone();
            byte[] received = null;
            using LedgerKey key = LedgerKey.FromExternalSigner(XrplWallet.FromSeed(Seed).PublicKey, m =>
            {
                CollectionAssert.AreEqual(Message, m);
                received = m;
                Array.Clear(m);
                return m;
            });

            key.Sign(message);
            Assert.AreNotSame(message, received);
            CollectionAssert.AreEqual(Message, message);
        }

        [TestMethod]
        public async Task ExternalSigner_IsCalledWithoutALock()
        {
            using ManualResetEventSlim entered = new ManualResetEventSlim();
            using ManualResetEventSlim release = new ManualResetEventSlim();
            byte[] signature = { 1 };
            LedgerKey key = LedgerKey.FromExternalSigner(XrplWallet.FromSeed(Seed).PublicKey, _ =>
            {
                entered.Set();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(30)));
                return signature;
            });

            Task<byte[]> signing = Task.Run(() => key.Sign(Message));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
            await Task.Run(key.Dispose).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.ThrowsExactly<ObjectDisposedException>(() => key.Sign(Message));

            release.Set();
            Assert.AreSame(signature, await signing);
        }

        [TestMethod]
        public void ExternalSigner_WrongUse()
        {
            string publicKey = XrplWallet.FromSeed(Seed).PublicKey;
            Assert.ThrowsExactly<ArgumentNullException>(() => LedgerKey.FromExternalSigner(null, m => m));
            Assert.ThrowsExactly<ArgumentNullException>(() => LedgerKey.FromExternalSigner(publicKey, null));
            Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.FromExternalSigner("04" + publicKey[2..], m => m));

            using LedgerKey key = LedgerKey.FromExternalSigner(publicKey, _ => null);
            Assert.ThrowsExactly<InvalidOperationException>(() => key.Sign(Message));
            Assert.ThrowsExactly<ArgumentNullException>(() => key.Sign(null));
        }

        [TestMethod]
        [DynamicData(nameof(Algorithms))]
        public void Verify_OnlyTheRightSignature(string algorithm)
        {
            using LedgerKey key = LedgerKey.FromEntropy(Entropy, algorithm);
            byte[] signature = key.Sign(Message);
            byte[] changed = (byte[])signature.Clone();
            changed[^1] ^= 1;

            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Message, signature));
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey.ToLowerInvariant(), Message, signature));
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Array.Empty<byte>(), key.Sign(Array.Empty<byte>())));
            Assert.IsFalse(LedgerKey.Verify(key.PublicKey, Encoding.UTF8.GetBytes("another"), signature));
            Assert.IsFalse(LedgerKey.Verify(key.PublicKey, Message, changed));
            Assert.IsFalse(LedgerKey.Verify(key.PublicKey, Message, signature[..^1]));
            Assert.IsFalse(LedgerKey.Verify(key.PublicKey, Message, Array.Empty<byte>()));
            Assert.ThrowsExactly<ArgumentNullException>(() => LedgerKey.Verify(key.PublicKey, Message, null));
            Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.Verify("00", Message, signature));
        }

        [TestMethod]
        public void Verify_WithAKeyThatIsNoPoint()
        {
            // No point of secp256k1 has the x coordinate 5; y = 2 is on no point of edwards25519.
            string secp256k1 = "02" + new string('0', 63) + "5";
            string ed25519 = "ED02" + new string('0', 62);
            byte[] signature = new byte[64];
            Assert.ThrowsExactly<ArgumentException>(() => LedgerKey.Verify(secp256k1, Message, signature));
            Assert.IsFalse(LedgerKey.Verify(ed25519, Message, signature));
        }

        [TestMethod]
        public void Verify_Secp256k1_TakesAHighS()
        {
            using LedgerKey key = LedgerKey.FromEntropy(Entropy, "secp256k1");
            byte[] low = key.Sign(Message);

            // DER: 30 len 02 lenR R 02 lenS S
            int sOffset = 4 + low[3] + 2;
            BigInteger order = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte[] s = (order - new BigInteger(low.AsSpan(sOffset), isBigEndian: true)).ToByteArray(isBigEndian: true);
            byte[] high = low[..(sOffset - 1)].Append((byte)s.Length).Concat(s).ToArray();
            high[1] = (byte)(high.Length - 2);

            CollectionAssert.AreNotEqual(low, high);
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Message, high));
        }

        [TestMethod]
        public void WalletKey_IsOneObject()
        {
            XrplWallet wallet = XrplWallet.FromSeed(Seed, Master);
            ConcurrentBag<LedgerKey> seen = new ConcurrentBag<LedgerKey>();
            Parallel.For(0, 64, _ => seen.Add(wallet.Key));
            Assert.IsTrue(seen.All(k => ReferenceEquals(k, wallet.Key)));

            // A regular key: the wallet has the account, the key only the address of itself.
            Assert.AreEqual(Master, wallet.ClassicAddress);
            Assert.AreEqual(XrplWallet.FromSeed(Seed).ClassicAddress, wallet.Key.DerivedAddress);
        }

        [TestMethod]
        public void WalletKey_WithoutPrivateKey_OnlyItThrows()
        {
            string publicKey = XrplWallet.FromSeed(Seed).PublicKey;
            XrplWallet wallet = new XrplWallet(publicKey, null);

            Assert.AreEqual(publicKey, wallet.PublicKey);
            Assert.AreEqual(XrplWallet.FromSeed(Seed).ClassicAddress, wallet.ClassicAddress);
            Assert.IsNull(wallet.PrivateKey);
            Assert.ThrowsExactly<InvalidOperationException>(() => wallet.Key);
            Assert.ThrowsExactly<InvalidOperationException>(() => wallet.Key);
            Assert.AreEqual("{}", JsonSerializer.Serialize(wallet));
            Assert.IsFalse(Newtonsoft.Json.JsonConvert.SerializeObject(wallet).Contains("\"Key\"", StringComparison.Ordinal));
        }

        [TestMethod]
        public void WalletKey_OfAPairThatDoesNotMatch()
        {
            XrplWallet other = XrplWallet.FromSeed(EdSeed);
            XrplWallet wallet = new XrplWallet(XrplWallet.FromSeed(Seed).PublicKey, other.PrivateKey);

            Assert.AreEqual(wallet.PublicKey, wallet.Key.PublicKey);
            Assert.AreEqual(XrplKeypairs.Sign(Message, other.PrivateKey), wallet.Key.Sign(Message).ToHex());
        }

        [TestMethod]
        public void WalletKey_LeavesTheWalletAsItWas()
        {
            XrplWallet wallet = XrplWallet.FromSeed(Seed);
            JsonSerializerOptions fields = new JsonSerializerOptions { IncludeFields = true };
            string json = JsonSerializer.Serialize(wallet, fields);
            string newtonsoft = Newtonsoft.Json.JsonConvert.SerializeObject(wallet);

            LedgerKey key = wallet.Key;
            Assert.AreEqual("{}", JsonSerializer.Serialize(wallet));
            Assert.AreEqual(json, JsonSerializer.Serialize(wallet, fields));
            Assert.AreEqual(newtonsoft, Newtonsoft.Json.JsonConvert.SerializeObject(wallet));

            key.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => wallet.Key.Sign(Message));
            Dictionary<string, object> transaction = new Dictionary<string, object>
            {
                ["TransactionType"] = "AccountSet",
                ["Account"] = wallet.ClassicAddress,
                ["Fee"] = "12",
                ["Sequence"] = 1u,
            };
            Assert.IsTrue(wallet.VerifyTransaction(wallet.Sign(transaction).TxBlob));
        }

        private static void AssertSameKey(XrplWallet wallet, LedgerKey key)
        {
            Assert.AreEqual(wallet.PublicKey, key.PublicKey);
            Assert.AreEqual(wallet.ClassicAddress, key.DerivedAddress);
            Assert.AreEqual(wallet.PublicKey.StartsWith("ED", StringComparison.Ordinal) ? "ed25519" : "secp256k1", key.Algorithm);
            byte[] signature = key.Sign(Message);
            Assert.AreEqual(XrplKeypairs.Sign(Message, wallet.PrivateKey), signature.ToHex());
            Assert.IsTrue(LedgerKey.Verify(key.PublicKey, Message, signature));
        }

        private static void AssertNoSecret(XrplWallet wallet, string text)
        {
            byte[] privateKey = wallet.PrivateKey.FromHex();
            Assert.IsFalse(text.Contains(wallet.PrivateKey[2..], StringComparison.OrdinalIgnoreCase), text);
            Assert.IsFalse(text.Contains(Convert.ToBase64String(privateKey), StringComparison.Ordinal), text);
            if (wallet.Seed != null)
            {
                Assert.IsFalse(text.Contains(wallet.Seed, StringComparison.Ordinal), text);
            }
        }

        private static void AssertNamesNoWord(string phrase, Exception exception)
        {
            // Case matters: "any" is also an English word, the phrase is in upper case.
            string[] said = exception.Message.Split([' ', '.', ',', '(', ')', '\''], StringSplitOptions.RemoveEmptyEntries);
            CollectionAssert.AreEqual(Array.Empty<string>(), said.Intersect(phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray());
        }

        private static void AssertRefused<TException>(string secret, Action<string> use) where TException : Exception
        {
            TException exception = Assert.Throws<TException>(() => use(secret));
            if (!string.IsNullOrEmpty(secret))
            {
                Assert.IsFalse(exception.ToString().Contains(secret, StringComparison.OrdinalIgnoreCase), exception.ToString());
            }
        }
    }
}
