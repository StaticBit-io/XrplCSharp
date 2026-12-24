using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

using Xrpl.Client.Json;
using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests.Recording
{
    /// <summary>
    /// What <see cref="XrplWallet"/> gives for every way of making one, wrong input included, as
    /// recorded before key derivation moved to Xrpl.Core. Funds depend on these values: a line that
    /// changes is a wallet somebody can no longer open. Never update a line to make the test pass.
    /// </summary>
    [TestClass]
    public class TestUWalletRecording
    {
        private const string Seed = "ssL9dv2W5RK8L3tuzQxYY6EaZhSxW";
        private const string EdSeed = "sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1";
        private const string Master = "rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93";
        private const string Bip39 = "assault rare scout seed design extend noble drink talk control guitar quote";
        private const string Rfc1751 = "CAB BETH HANK BIRD MEND SIGN GILD ANY KERN HYDE CHAT STUB";
        private const string Numbers = "556863 404730 402495 038856 113360 465825 112585 283320";
        private const string PublicKey = "030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D";
        private const string PrivateKey = "00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F";
        private const string EdPublicKey = "ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F";
        private const string EdPrivateKey = "ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C4D";
        private const string ScalarBelowOrder = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364140";
        private const string CurveOrder = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141";

        private const string Expected = """
            (not recorded yet)
            """;

        private const string ExpectedWithSecp256k1AsDefault = """
            (not recorded yet)
            """;

        [TestMethod]
        public void TestURecording_IsWhatThePublishedWalletGives()
        {
            List<string> actual = new List<string>();
            void Record(string name, Func<XrplWallet> make) => actual.Add($"{name} => {Describe(() => Show(make()))}");
            void RecordText(string name, Func<string> make) => actual.Add($"{name} => {Describe(make)}");

            Record("seed secp256k1", () => XrplWallet.FromSeed(Seed));
            Record("seed ed25519", () => XrplWallet.FromSeed(EdSeed));
            Record("seed secp256k1 as ed25519", () => XrplWallet.FromSeed(Seed, null, "ed25519"));
            Record("seed ed25519 as secp256k1", () => XrplWallet.FromSeed(EdSeed, null, "secp256k1"));
            Record("seed unknown algorithm", () => XrplWallet.FromSeed(EdSeed, null, "foo"));
            Record("seed algorithm in upper case", () => XrplWallet.FromSeed(EdSeed, null, "ED25519"));
            Record("seed empty algorithm", () => XrplWallet.FromSeed(EdSeed, null, ""));
            Record("seed master", () => XrplWallet.FromSeed(Seed, Master));
            Record("seed null", () => XrplWallet.FromSeed(null));
            Record("seed empty", () => XrplWallet.FromSeed(""));
            Record("seed too short", () => XrplWallet.FromSeed("ssL"));
            Record("seed bad checksum", () => XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSxX"));
            Record("seed illegal character", () => XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSx0"));
            Record("seed trailing space", () => XrplWallet.FromSeed(Seed + " "));
            Record("seed is an address", () => XrplWallet.FromSeed(Master));

            Record("private key secp256k1", () => XrplWallet.FromPrivateKey(PrivateKey));
            Record("private key ed25519", () => XrplWallet.FromPrivateKey(EdPrivateKey));
            Record("private key without prefix", () => XrplWallet.FromPrivateKey(PrivateKey[2..]));
            Record("private key lower case", () => XrplWallet.FromPrivateKey(PrivateKey.ToLowerInvariant()));
            Record("private key ed25519 lower case", () => XrplWallet.FromPrivateKey(EdPrivateKey.ToLowerInvariant()));
            Record("private key with spaces", () => XrplWallet.FromPrivateKey(" " + PrivateKey.Insert(10, " ") + "\n"));
            Record("private key 34 bytes with leading zeros", () => XrplWallet.FromPrivateKey("00" + PrivateKey));
            Record("private key 32 bytes that start with ED", () => XrplWallet.FromPrivateKey(EdPrivateKey[..64]));
            Record("private key one byte", () => XrplWallet.FromPrivateKey("07"));
            Record("private key highest scalar", () => XrplWallet.FromPrivateKey("00" + ScalarBelowOrder));
            Record("private key master", () => XrplWallet.FromPrivateKey(PrivateKey, Master));
            Record("private key null", () => XrplWallet.FromPrivateKey(null));
            Record("private key empty", () => XrplWallet.FromPrivateKey(""));
            Record("private key not hex", () => XrplWallet.FromPrivateKey("00zz"));
            Record("private key odd digits", () => XrplWallet.FromPrivateKey(PrivateKey[1..]));
            Record("private key zero", () => XrplWallet.FromPrivateKey(new string('0', 66)));
            Record("private key curve order", () => XrplWallet.FromPrivateKey("00" + CurveOrder));
            Record("private key unknown prefix", () => XrplWallet.FromPrivateKey("01" + PrivateKey[2..]));
            Record("private key ed25519 too long", () => XrplWallet.FromPrivateKey(EdPrivateKey + "00"));
            Record("private key is a seed", () => XrplWallet.FromPrivateKey(Seed));

            Record("entropy default", () => XrplWallet.FromEntropy(Entropy(16)));
            Record("entropy zero", () => XrplWallet.FromEntropy(new byte[16]));
            Record("entropy ed25519", () => XrplWallet.FromEntropy(Entropy(16), null, "ed25519"));
            Record("entropy secp256k1", () => XrplWallet.FromEntropy(Entropy(16), null, "secp256k1"));
            Record("entropy master", () => XrplWallet.FromEntropy(Entropy(16), Master));
            Record("entropy unknown algorithm", () => XrplWallet.FromEntropy(Entropy(16), null, "foo"));
            Record("entropy 15 bytes", () => XrplWallet.FromEntropy(Entropy(15)));
            Record("entropy 17 bytes", () => XrplWallet.FromEntropy(Entropy(17), null, "secp256k1"));
            Record("entropy empty", () => XrplWallet.FromEntropy(Array.Empty<byte>()));
            Record("entropy 15 bytes and unknown algorithm", () => XrplWallet.FromEntropy(Entropy(15), null, "foo"));

            Record("bip39", () => XrplWallet.FromMnemonic(Bip39));
            Record("bip39 24 words", () => XrplWallet.FromMnemonic(string.Join(" ", Enumerable.Repeat("abandon", 23)) + " art"));
            Record("bip39 encoding bip39", () => XrplWallet.FromMnemonic(Bip39, encoding: "bip39"));
            Record("bip39 unknown encoding", () => XrplWallet.FromMnemonic(Bip39, encoding: "foo"));
            Record("bip39 ed25519", () => XrplWallet.FromMnemonic(Bip39, algorithm: "ed25519"));
            Record("bip39 unknown algorithm", () => XrplWallet.FromMnemonic(Bip39, algorithm: "foo"));
            Record("bip39 path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: "m/44'/144'/1'/0/7"));
            Record("bip39 passphrase", () => XrplWallet.FromMnemonic(Bip39, passphrase: "p\u00e4ss phrase"));
            Record("bip39 empty passphrase", () => XrplWallet.FromMnemonic(Bip39, passphrase: ""));
            Record("bip39 master", () => XrplWallet.FromMnemonic(Bip39, Master));
            Record("bip39 upper case", () => XrplWallet.FromMnemonic(Bip39.ToUpperInvariant()));
            Record("bip39 extra spaces", () => XrplWallet.FromMnemonic("  " + Bip39.Replace(" ", "  ") + " "));
            Record("bip39 spanish", () => XrplWallet.FromMnemonic(string.Join(" ", Enumerable.Repeat("\u00e1baco", 11)) + " abierto"));
            Record("bip39 null", () => XrplWallet.FromMnemonic(null));
            Record("bip39 empty", () => XrplWallet.FromMnemonic(""));
            Record("bip39 11 words", () => XrplWallet.FromMnemonic(Bip39[..Bip39.LastIndexOf(' ')]));
            Record("bip39 13 words", () => XrplWallet.FromMnemonic(Bip39 + " quote"));
            Record("bip39 bad checksum", () => XrplWallet.FromMnemonic(Bip39.Replace("quote", "abandon")));
            Record("bip39 unknown word", () => XrplWallet.FromMnemonic(Bip39.Replace("quote", "notaword")));
            Record("bip39 bad path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: "m/foo"));
            Record("bip39 empty path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: ""));

            Record("rfc1751 default", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751"));
            Record("rfc1751 ed25519", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "ed25519"));
            Record("rfc1751 secp256k1", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "secp256k1"));
            Record("rfc1751 unknown algorithm", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "foo"));
            Record("rfc1751 lower case", () => XrplWallet.FromMnemonic(Rfc1751.ToLowerInvariant(), encoding: "rfc1751"));
            Record("rfc1751 path and passphrase", () => XrplWallet.FromMnemonic(Rfc1751, null, "m/foo", "rfc1751", null, "x"));
            Record("rfc1751 master", () => XrplWallet.FromMnemonic(Rfc1751, Master, encoding: "rfc1751"));
            Record("rfc1751 encoding in upper case", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "RFC1751"));
            Record("rfc1751 null", () => XrplWallet.FromMnemonic(null, encoding: "rfc1751"));
            Record("rfc1751 empty", () => XrplWallet.FromMnemonic("", encoding: "rfc1751"));
            Record("rfc1751 6 words", () => XrplWallet.FromMnemonic("CAB BETH HANK BIRD MEND SIGN", encoding: "rfc1751"));
            Record("rfc1751 11 words", () => XrplWallet.FromMnemonic(Rfc1751[..Rfc1751.LastIndexOf(' ')], encoding: "rfc1751"));
            Record("rfc1751 18 words", () => XrplWallet.FromMnemonic(Rfc1751 + " CAB BETH HANK BIRD MEND SIGN", encoding: "rfc1751"));
            Record("rfc1751 parity", () => XrplWallet.FromMnemonic(Rfc1751.Replace("SIGN", "SILK"), encoding: "rfc1751"));
            Record("rfc1751 unknown word", () => XrplWallet.FromMnemonic(Rfc1751.Replace("STUB", "NOTAWORD"), encoding: "rfc1751"));

            Record("numbers default", () => XrplWallet.FromXummNumbers(Numbers.Split(' ')));
            Record("numbers ed25519", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "ed25519"));
            Record("numbers null algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), null));
            Record("numbers unknown algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "foo"));
            Record("numbers master", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "secp256k1", Master));
            Record("numbers null", () => XrplWallet.FromXummNumbers(null));
            Record("numbers 7", () => XrplWallet.FromXummNumbers(Numbers.Split(' ')[1..]));
            Record("numbers bad checksum", () => XrplWallet.FromXummNumbers(Numbers.Replace("556863", "556862").Split(' ')));
            Record("numbers null element", () => XrplWallet.FromXummNumbers(new string[8]));
            Record("numbers value above 65535", () => XrplWallet.FromXummNumbers(Numbers.Replace("556863", "655360").Split(' ')));

            Record("secret string default", () => XrplWallet.FromSecretString(Numbers));
            Record("secret string ed25519", () => XrplWallet.FromSecretString(Numbers, "ed25519"));
            Record("secret string null algorithm", () => XrplWallet.FromSecretString(Numbers, null));
            Record("secret string whitespace", () => XrplWallet.FromSecretString("\t" + Numbers.Replace(" ", " \r\n") + " "));
            Record("secret string null", () => XrplWallet.FromSecretString(null));
            Record("secret string empty", () => XrplWallet.FromSecretString(""));
            Record("secret string 7", () => XrplWallet.FromSecretString(Numbers[7..]));
            Record("secret string bad checksum", () => XrplWallet.FromSecretString(Numbers.Replace("556863", "556862")));

            const string text = "  Random TEXT\r\nfor \t a\rnew\u00a0w\u00c4llet \u00df ";
            foreach (TextWalletKdf kdf in new[] { TextWalletKdf.Sha256, TextWalletKdf.Pbkdf2 })
            {
                Record($"text {kdf}", () => XrplWallet.FromNormalizedText(text, kdf: kdf));
                Record($"text {kdf} salt", () => XrplWallet.FromNormalizedText(text, " s\u00c4lt ", kdf: kdf));
                Record($"text {kdf} blank salt", () => XrplWallet.FromNormalizedText(text, "  ", kdf: kdf));
                Record($"text {kdf} case sensitive", () => XrplWallet.FromNormalizedText(text, "salt", false, kdf: kdf));
                Record($"text {kdf} secp256k1", () => XrplWallet.FromNormalizedText(text, "salt", true, "secp256k1", kdf: kdf));
                Record($"text {kdf} ed25519 master", () => XrplWallet.FromNormalizedText(text, "salt", true, "ed25519", Master, kdf));
                Record($"text {kdf} empty", () => XrplWallet.FromNormalizedText("", kdf: kdf));
            }
            Record("text null", () => XrplWallet.FromNormalizedText(null));
            Record("text unknown algorithm", () => XrplWallet.FromNormalizedText(text, algorithm: "foo"));
            Record("text unknown kdf", () => XrplWallet.FromNormalizedText(text, kdf: (TextWalletKdf)7));
            Record("text null and unknown kdf", () => XrplWallet.FromNormalizedText(null, kdf: (TextWalletKdf)7));

            Record("pair", () => new XrplWallet(PublicKey, PrivateKey));
            Record("pair seed", () => new XrplWallet(PublicKey, PrivateKey, null, Seed));
            Record("pair that does not match", () => new XrplWallet(PublicKey, EdPrivateKey));
            Record("pair without private key", () => new XrplWallet(PublicKey, null));
            Record("pair lower case", () => new XrplWallet(PublicKey.ToLowerInvariant(), PrivateKey.ToLowerInvariant()));
            Record("pair private key not hex", () => new XrplWallet(PublicKey, "foo"));
            Record("pair public key not hex", () => new XrplWallet("foo", PrivateKey));
            Record("pair public key not hex, master", () => new XrplWallet("foo", "bar", Master));
            Record("pair short public key", () => new XrplWallet("0102", PrivateKey));
            Record("pair null public key", () => new XrplWallet(null, PrivateKey));

            RecordText("sign", () => Sign(new XrplWallet(PublicKey, PrivateKey)));
            RecordText("sign ed25519", () => Sign(new XrplWallet(EdPublicKey, EdPrivateKey)));
            RecordText("sign pair that does not match", () => Sign(new XrplWallet(PublicKey, EdPrivateKey)));
            RecordText("sign without private key", () => Sign(new XrplWallet(PublicKey, null)));
            RecordText("sign private key not hex", () => Sign(new XrplWallet(PublicKey, "foo")));

            XrplWallet wallet = XrplWallet.FromSeed(Seed);
            RecordText("json System.Text.Json", () => JsonSerializer.Serialize(wallet));
            RecordText("json System.Text.Json fields", () => JsonSerializer.Serialize(wallet, new JsonSerializerOptions { IncludeFields = true }));
            RecordText("json XrplJsonOptions", () => JsonSerializer.Serialize(wallet, XrplJsonOptions.Default));
            RecordText("json Newtonsoft.Json", () => Newtonsoft.Json.JsonConvert.SerializeObject(wallet));
            RecordText("json Newtonsoft.Json without private key", () => Newtonsoft.Json.JsonConvert.SerializeObject(new XrplWallet(PublicKey, null)));
            RecordText("ToString", () => wallet.ToString());

            Compare(Expected, actual);
        }

        [TestMethod]
        [DoNotParallelize]
        public void TestURecording_WithAnotherDefaultAlgorithm()
        {
            List<string> actual = new List<string>();
            void Record(string name, Func<XrplWallet> make) => actual.Add($"{name} => {Describe(() => Show(make()))}");

            string saved = XrplWallet.DEFAULT_ALGORITHM;
            try
            {
                XrplWallet.DEFAULT_ALGORITHM = "secp256k1";
                Record("entropy", () => XrplWallet.FromEntropy(Entropy(16)));
                Record("entropy ed25519", () => XrplWallet.FromEntropy(Entropy(16), null, "ed25519"));
                Record("text", () => XrplWallet.FromNormalizedText("text"));
                Record("text ed25519", () => XrplWallet.FromNormalizedText("text", algorithm: "ed25519"));
                Record("numbers null algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), null));
                Record("seed", () => XrplWallet.FromSeed(EdSeed));
                actual.Add($"generate => {Kind(XrplWallet.Generate())}");
                actual.Add($"null entropy => {Kind(XrplWallet.FromEntropy(null))}");

                XrplWallet.DEFAULT_ALGORITHM = "foo";
                Record("unknown default, entropy", () => XrplWallet.FromEntropy(Entropy(16)));
                Record("unknown default, text", () => XrplWallet.FromNormalizedText("text"));

                XrplWallet.DEFAULT_ALGORITHM = null;
                Record("null default, entropy", () => XrplWallet.FromEntropy(Entropy(16)));
            }
            finally
            {
                XrplWallet.DEFAULT_ALGORITHM = saved;
            }

            Compare(ExpectedWithSecp256k1AsDefault, actual);
        }

        [TestMethod]
        public void TestURecording_GeneratedWallets()
        {
            Assert.AreEqual("ED ED sEd", Kind(XrplWallet.Generate()));
            Assert.AreEqual("ED ED sEd", Kind(XrplWallet.Generate("ed25519")));
            Assert.AreEqual("secp256k1 00 s", Kind(XrplWallet.Generate("secp256k1")));
            Assert.AreEqual("secp256k1 00 s", Kind(XrplWallet.FromEntropy(null, null, "secp256k1")));
            Assert.AreNotEqual(XrplWallet.Generate().Seed, XrplWallet.Generate().Seed);
        }

        private static byte[] Entropy(int length) => Enumerable.Range(1, length).Select(i => (byte)(i * 7)).ToArray();

        private static string Sign(XrplWallet wallet) =>
            wallet.Sign(new Dictionary<string, object>
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Master,
                ["Destination"] = "rrrrrrrrrrrrrrrrrrrrBZbvji",
                ["Amount"] = "1",
                ["Fee"] = "12",
                ["Sequence"] = 1u,
            }).TxBlob;

        private static string Show(XrplWallet wallet) =>
            string.Join(" | ", Text(wallet.PublicKey), Text(wallet.PrivateKey), Text(wallet.Seed), Text(wallet.ClassicAddress));

        private static string Kind(XrplWallet wallet) =>
            $"{(wallet.PublicKey.StartsWith("ED", StringComparison.Ordinal) ? "ED" : "secp256k1")} {wallet.PrivateKey[..2]} {(wallet.Seed.StartsWith("sEd", StringComparison.Ordinal) ? "sEd" : "s")}";

        private static string Text(string value) => value ?? "(null)";

        private static string Describe(Func<string> make)
        {
            string result;
            try
            {
                result = make();
            }
            catch (Exception e)
            {
                result = $"{e.GetType().FullName}: {e.Message}";
                for (Exception inner = e.InnerException; inner != null; inner = inner.InnerException)
                {
                    result += $" <- {inner.GetType().FullName}: {inner.Message}";
                }
            }

            // Messages of the runtime hold the line break of the operating system.
            return result.Replace("\r\n", "\n").Replace("\n", "\\n");
        }

        private static void Compare(string expected, List<string> actual)
        {
            string[] lines = expected.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            StringBuilder differences = new StringBuilder();
            for (int i = 0; i < Math.Max(lines.Length, actual.Count); i++)
            {
                string was = i < lines.Length ? lines[i] : "(no line)";
                string now = i < actual.Count ? actual[i] : "(no line)";
                if (!string.Equals(was, now, StringComparison.Ordinal))
                {
                    differences.Append("\nwas: ").Append(was).Append("\nnow: ").Append(now);
                }
            }

            if (differences.Length > 0)
            {
                Assert.Fail(differences.ToString());
            }
        }
    }
}
