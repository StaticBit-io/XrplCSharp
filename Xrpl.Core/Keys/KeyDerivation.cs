#nullable enable

using System;
using System.ComponentModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using NBitcoin;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Keypairs;
using Xrpl.Wallet;

namespace Xrpl.Core
{
    /// <summary>
    /// Derives key pairs from everything a key can be made of. For the client libraries; an
    /// application uses the factories of <see cref="LedgerKey"/> or of its wallet class.
    /// </summary>
    /// <remarks>
    /// Funds depend on these results: the same input has to give the same key for ever. Where a seed
    /// is made, the algorithm is an argument without a default, because the default of
    /// <c>XrplWallet</c> can be changed by the application and is not visible here.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class KeyDerivation
    {
        internal const string Ed25519 = "ed25519";
        internal const string Secp256k1 = "secp256k1";
        private const string Rfc1751Encoding = "rfc1751";

        /// <summary>Derives the key pair of a seed.</summary>
        /// <param name="seed">The base58 seed.</param>
        /// <param name="algorithm">
        /// <c>ed25519</c>, or any other text for secp256k1; the algorithm the seed itself names when null.
        /// </param>
        /// <exception cref="EncodingFormatException">The seed is malformed.</exception>
        public static DerivedKey FromSeed(string seed, string? algorithm = null)
        {
            IXrplKeyPair pair = XrplKeypairs.DeriveKeypair(seed, algorithm);
            return Create(pair.Id(), pair.Pk(), seed);
        }

        /// <summary>Derives the public key of a private key, which is returned as it was given.</summary>
        /// <param name="privateKey">The private key, hex, as <see cref="XrplKeypairs.DerivePublicKeyFromPrivateKey"/> takes it.</param>
        /// <exception cref="FormatException">The key is not hex.</exception>
        /// <exception cref="ArgumentException">The key is not a valid secp256k1 scalar.</exception>
        public static DerivedKey FromPrivateKey(string privateKey) =>
            Create(XrplKeypairs.DerivePublicKeyFromPrivateKey(privateKey), privateKey, null);

        /// <summary>Makes a seed of entropy and derives its key pair.</summary>
        /// <param name="entropy">The 16 bytes of the seed; random ones when null.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <exception cref="EncodingFormatException">The entropy is not 16 bytes.</exception>
        /// <exception cref="InvalidOperationException">The algorithm is unknown.</exception>
        public static DerivedKey FromEntropy(byte[]? entropy, string algorithm) =>
            FromSeed(XrplKeypairs.GenerateSeed(entropy, algorithm), algorithm);

        /// <summary>Derives the key pair of a mnemonic.</summary>
        /// <param name="mnemonic">The words, separated by spaces.</param>
        /// <param name="derivationPath">The BIP-32 path; <c>m/44'/144'/0'/0/0</c> when null. Not used with RFC 1751.</param>
        /// <param name="encoding"><c>rfc1751</c>, or anything else for BIP-39.</param>
        /// <param name="algorithm">
        /// With RFC 1751 <c>ed25519</c>, otherwise secp256k1. Not used with BIP-39, whose keys are always secp256k1.
        /// </param>
        /// <param name="passphrase">The BIP-39 passphrase. Not used with RFC 1751.</param>
        /// <exception cref="ValidationException">The words are not a BIP-39 mnemonic.</exception>
        /// <exception cref="ArgumentException">
        /// <b>Breaking</b>: an RFC 1751 phrase of 7 to 11 words. A wallet that was made of one is reached by appending the word
        /// <c>A</c> for each missing word.
        /// </exception>
        public static DerivedKey FromMnemonic(
            string mnemonic,
            string? derivationPath = null,
            string? encoding = null,
            string? algorithm = null,
            string? passphrase = null)
        {
            if (IsRfc1751(encoding))
            {
                ThrowIfRfc1751IsShort(mnemonic);
                byte[] entropy = RFC1751.RFC1751MnemonicToKey(mnemonic);
                string seed = XrplCodec.EncodeSeed(entropy, algorithm == Ed25519 ? Ed25519 : Secp256k1);
                return FromSeed(seed, algorithm);
            }

            (byte[] privateKey, string publicKey) = DeriveBip39(mnemonic, derivationPath, passphrase);
            return Create(publicKey, Convert.ToHexString(privateKey), null);
        }

        /// <summary>Derives the key pair of eight secret numbers.</summary>
        /// <param name="numbers">Eight groups of six digits.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <exception cref="ArgumentException">The numbers are malformed or a checksum does not match.</exception>
        /// <exception cref="InvalidOperationException">The algorithm is unknown.</exception>
        public static DerivedKey FromSecretNumbers(string[] numbers, string algorithm) =>
            FromEntropy(XummExtension.EntropyFromXummNumbers(numbers), algorithm);

        /// <summary>Derives the key pair of secret numbers in one string.</summary>
        /// <param name="secret">Eight groups of six digits, separated by whitespace.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <exception cref="ArgumentException">The numbers are malformed or a checksum does not match.</exception>
        /// <exception cref="InvalidOperationException">The algorithm is unknown.</exception>
        public static DerivedKey FromSecretString(string secret, string algorithm) =>
            FromSecretNumbers(XummExtension.ParseSecretString(secret), algorithm);

        /// <summary>Derives a key pair from any text, after its whitespace has been normalized.</summary>
        /// <param name="text">The text.</param>
        /// <param name="salt">A salt, trimmed; none when null or blank.</param>
        /// <param name="caseInsensitive">Whether the text is put into lower case first.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <param name="kdf">How the text becomes entropy.</param>
        /// <exception cref="ArgumentOutOfRangeException">The <paramref name="kdf"/> is unknown.</exception>
        /// <exception cref="InvalidOperationException">The algorithm is unknown.</exception>
        public static DerivedKey FromNormalizedText(string text, string? salt, bool caseInsensitive, string algorithm, TextWalletKdf kdf) =>
            FromEntropy(EntropyFromText(text, salt, caseInsensitive, kdf), algorithm);

        internal static bool IsRfc1751(string? encoding) => encoding == Rfc1751Encoding;

        /// <summary>The message about an RFC 1751 phrase of <paramref name="count"/> words, which does not name a word.</summary>
        internal static string Rfc1751CountMessage(int count)
        {
            string message = $"An RFC 1751 phrase has 12 words, not {count}.";
            return count is >= ShortestAcceptedOnce and < 12
                ? message + " A word may be missing. A wallet that an earlier version of this library made of such a shorter phrase "
                    + "is reached with the same phrase: append the word A for each missing word."
                : message;
        }

        // The decoder reads a phrase of 7 to 11 words as if the word A, which stands for zero bits, were in each empty place,
        // and one phrase in four passes its check: the wallet of another account. Every other wrong number of words fails on
        // its own, as before. Words are what stands between single spaces, as the decoder reads them.
        private static void ThrowIfRfc1751IsShort(string mnemonic)
        {
            string[]? words = mnemonic?.Split(' ');
            if (words is { Length: >= ShortestAcceptedOnce and < 12 } && Array.IndexOf(words, string.Empty) < 0)
            {
                throw new ArgumentException(Rfc1751CountMessage(words.Length), nameof(mnemonic));
            }
        }

        private const int ShortestAcceptedOnce = 7;

        /// <summary>The key a BIP-39 mnemonic gives, the private one in the 33-byte XRPL form. The caller clears it.</summary>
        internal static (byte[] PrivateKey, string PublicKey) DeriveBip39(string mnemonic, string? derivationPath, string? passphrase)
        {
            if (!IsValidBip39Mnemonic(mnemonic))
            {
                throw new ValidationException("Unable to parse the given mnemonic using bip39 encoding");
            }

            ExtKey masterNode = new Mnemonic(mnemonic).DeriveExtKey(passphrase);
            using Key masterKey = masterNode.PrivateKey;
            ExtKey node = masterNode.Derive(new KeyPath(derivationPath ?? "m/44'/144'/0'/0/0"));
            using Key key = node.PrivateKey;

            byte[] scalar = key.ToBytes();
            try
            {
                // The 00 prefix marks a secp256k1 key, as for a seed-derived key and in xrpl.js.
                byte[] privateKey = new byte[33];
                scalar.CopyTo(privateKey, 1);
                return (privateKey, key.PubKey.ToHex().ToUpperInvariant());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(scalar);
            }
        }

        /// <summary>The 16 bytes of seed entropy a text gives.</summary>
        internal static byte[] EntropyFromText(string text, string? salt, bool caseInsensitive, TextWalletKdf kdf)
        {
            string normalized = NormalizeText(text, caseInsensitive);

            return kdf switch
            {
                TextWalletKdf.Sha256 => DeriveSeedWithSha256(normalized, salt),
                TextWalletKdf.Pbkdf2 => DeriveSeedWithPbkdf2(normalized, salt),
                _ => throw new ArgumentOutOfRangeException(nameof(kdf), kdf, "Unsupported KDF")
            };
        }

        private static DerivedKey Create(string publicKey, string privateKey, string? seed) =>
            new DerivedKey(publicKey, privateKey, seed, XrplKeypairs.GetAlgorithmFromKey(publicKey));

        private static bool IsValidBip39Mnemonic(string mnemonic)
        {
            try
            {
                return new Mnemonic(mnemonic).IsValidChecksum;
            }
            catch
            {
                return false;
            }
        }

        private static byte[] DeriveSeedWithSha256(string text, string? salt, int seedLength = 16)
        {
            if (!string.IsNullOrWhiteSpace(salt))
                text += "::" + salt.Trim();

            byte[] entropy = SHA256.HashData(Encoding.UTF8.GetBytes(text));

            return entropy.Take(seedLength).ToArray(); // 16 bytes = 128 bits
        }

        private static byte[] DeriveSeedWithPbkdf2(
            string normalized,
            string? salt,
            int iterations = 100_000,
            int seedLength = 16)
        {
            byte[] passwordBytes = Encoding.UTF8.GetBytes(normalized);

            // The salt is taken as it is, but for the whitespace around it.
            byte[] saltBytes = string.IsNullOrWhiteSpace(salt) ? [] : Encoding.UTF8.GetBytes(salt.Trim());

            return Rfc2898DeriveBytes.Pbkdf2(passwordBytes, saltBytes, iterations, HashAlgorithmName.SHA256, seedLength);
        }

        private static string NormalizeText(string input, bool caseInsensitive)
        {
            string normalized = input
                .Trim()
                .Replace("\r\n", "\n") // Windows -> Unix
                .Replace("\r", "\n");  // Mac -> Unix
            if (caseInsensitive)
            {
                normalized = normalized.ToLowerInvariant();
            }

            // Runs of spaces and line breaks become a single space.
            return string.Join(" ", normalized.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
