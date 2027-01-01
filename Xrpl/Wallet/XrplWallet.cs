using NBitcoin;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Core;
using Xrpl.Keypairs;
using Xrpl.Models.Transactions;
using Xrpl.Models.Utils;
using Xrpl.Utils.Hashes;

// Xrpl.Utils.Hashes declares a HashPrefix of its own; the codec's is the one that prefixes a signing preimage.
using HashPrefix = Xrpl.BinaryCodec.Hashing.HashPrefix;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/Wallet/index.ts

namespace Xrpl.Wallet
{
    public class SignatureResult
    {
        [JsonPropertyName("tx_blob")]
        public string TxBlob { get; set; }

        [JsonPropertyName("hash")]
        public string Hash { get; set; }

        public SignatureResult(string txBlob, string hash)
        {
            TxBlob = txBlob;
            Hash = hash;
        }

        public Dictionary<string, object> GetTxDictionary()
        {
            if (TxBlob == null)
            {
                throw new NullReferenceException(nameof(TxBlob));
            }

            var dic = XrplBinaryCodec.Decode(TxBlob);
            dic["hash"] = Hash; // add hash to the dictionary for convenience
            return JsonSerializer.Deserialize<Dictionary<string, object>>(dic.ToString(), XrplJsonOptions.Default);
        }

        /// <summary>
        /// The signed blob decoded back into a typed transaction.
        /// </summary>
        /// <exception cref="ValidationException">
        /// The blob carries a top-level field no model property claims, so the returned object
        /// would not represent it. Signing that object again produces a blob missing the field.
        /// Failing loudly is the point: the caller is told what would have been lost rather than
        /// submitting a transaction the node will reject or read differently. The co-signatures
        /// <c>CounterpartySignature</c> (LoanSet) and <c>SponsorSignature</c> are modelled and
        /// kept, so a partially signed blob decodes and its submitter can sign the result.
        /// </exception>
        public ITransactionRequest GetTx()
        {
            if (TxBlob == null)
            {
                throw new NullReferenceException(nameof(TxBlob));
            }

            JsonObject decoded = XrplBinaryCodec.Decode(TxBlob).AsObject();
            ITransactionRequest transaction = JsonSerializer.Deserialize<TransactionRequest>(
                decoded.ToString(), XrplJsonOptions.Default);

            string reemitted = JsonSerializer.Serialize(transaction, transaction.GetType(), XrplJsonOptions.Default);
            using JsonDocument roundTripped = JsonDocument.Parse(reemitted);

            List<string> dropped = new List<string>();
            foreach (KeyValuePair<string, JsonNode> member in decoded)
            {
                if (!roundTripped.RootElement.TryGetProperty(member.Key, out _))
                {
                    dropped.Add(member.Key);
                }
            }

            if (dropped.Count > 0)
            {
                throw new ValidationException(
                    "Decoding this blob into a typed transaction would drop "
                    + string.Join(", ", dropped)
                    + " - no model property carries it, so signing the result would produce a blob without it. "
                    + "Work from TxBlob instead (see LoanSigningHelper/SponsorSigningHelper for the co-signing flows).");
            }

            return transaction;
        }
    }

    public class XrplWallet
    {

        public static string DEFAULT_ALGORITHM = Ed25519;
        public const string Ed25519 = "ed25519";
        public const string Secp256k1 = "secp256k1";

        public readonly string PublicKey;
        public readonly string PrivateKey;
        public readonly string ClassicAddress;
        public readonly string Seed;

        /// <summary>
        /// Creates a new Wallet.
        /// </summary>
        /// <remarks>
        /// <b>Breaking</b>: the two keys have to belong together. Such a wallet would show the address of the public key and sign
        /// with the other one: the node refuses its transactions, and nobody can move what is sent to that address without the
        /// right private key. The keys are compared when the private key can be read as one; a wallet without a private key, or
        /// with a text that is no key, is made as before.
        /// </remarks>
        /// <param name="publicKey">The public key for the account.</param>
        /// <param name="privateKey">The private key used for signing transactions for the account.</param>
        /// <param name="masterAddress">Include if a Wallet uses a Regular Key Pair. It must be the master address of the account.</param>
        /// <param name="seed">The seed used to derive the account keys.</param>
        /// <exception cref="ArgumentException">
        /// <b>Breaking</b>: <paramref name="publicKey"/> is not the public key of <paramref name="privateKey"/>.
        /// </exception>
        public XrplWallet(string publicKey, string privateKey, string? masterAddress = null, string? seed = null)
        {
            this.PublicKey = publicKey;
            this.PrivateKey = privateKey;
            this.ClassicAddress = masterAddress ?? XrplKeypairs.DeriveAddress(publicKey);
            // After the address, so that a public key that is no hex text fails as it did.
            RequireOnePair(publicKey, privateKey);
            this.Seed = seed;
        }

        /// <summary>
        /// A wallet whose signatures come from <paramref name="signBytes"/> rather than a key string:
        /// the engine behind <see cref="XrplSigningKey"/>, which keeps its key in a byte array.
        /// <see cref="PrivateKey"/> and <see cref="Seed"/> are null on it.
        /// </summary>
        internal XrplWallet(string publicKey, string classicAddress, Func<byte[], string> signBytes)
        {
            this.PublicKey = publicKey;
            this.ClassicAddress = classicAddress;
            _signBytes = signBytes ?? throw new ArgumentNullException(nameof(signBytes));
        }

        // Nothing to compare without both keys, and a private key that cannot be read gives no public key to compare with: such
        // a wallet cannot sign, and says so when it is asked to.
        private static void RequireOnePair(string publicKey, string privateKey)
        {
            if (string.IsNullOrEmpty(publicKey) || string.IsNullOrEmpty(privateKey))
            {
                return;
            }

            string derived;
            try
            {
                using LedgerKey pair = LedgerKey.FromPrivateKey(privateKey);
                derived = pair.PublicKey;
            }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                return;
            }

            bool belong;
            try
            {
                belong = publicKey.FromHex().AsSpan().SequenceEqual(derived.FromHex());
            }
            catch (FormatException)
            {
                belong = false;
            }

            if (!belong)
            {
                // The keys stay out of the message: one of them is a secret, and they may have been given in the wrong order.
                // 64 hex digits without a prefix are read as a secp256k1 key, also beside an Ed25519 public key.
                string prefix = privateKey.Length == 64 && publicKey.StartsWith("ED", StringComparison.OrdinalIgnoreCase)
                    ? " An Ed25519 private key is written with the prefix ED before its 64 hex digits."
                    : string.Empty;
                throw new ArgumentException("The public key and the private key do not belong together." + prefix, nameof(publicKey));
            }
        }

        private readonly Func<byte[], string>? _signBytes;

        private LedgerKey? _key;

        /// <summary>
        /// The key pair of this wallet as a <see cref="LedgerKey"/>, which signs bytes and shows no
        /// secret. Not part of the JSON of the wallet.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Made of <see cref="PublicKey"/> and <see cref="PrivateKey"/> on first use, and the same
        /// object from then on; both fields are read-only, so it cannot become outdated. The two were
        /// compared when the wallet was made. <see cref="LedgerKey.DerivedAddress"/> is not
        /// <see cref="ClassicAddress"/> when the wallet has a master address.
        /// </para>
        /// <para>
        /// The object belongs to the wallet. Disposing it ends its use for everyone who has it and
        /// erases its own copy of the key only: the strings of the wallet stay, and the wallet still
        /// signs with them.
        /// </para>
        /// </remarks>
        /// <exception cref="InvalidOperationException">The wallet has no private key.</exception>
        /// <exception cref="FormatException">A key of the wallet is not hex.</exception>
        /// <exception cref="ArgumentException">A key of the wallet does not have the form of one.</exception>
        // IgnoreDataMember is what Newtonsoft.Json reads; it does not know the attribute of System.Text.Json.
        [JsonIgnore]
        [IgnoreDataMember]
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public LedgerKey Key
        {
            get
            {
                LedgerKey? existing = Volatile.Read(ref _key);
                if (existing != null)
                {
                    return existing;
                }

                if (string.IsNullOrEmpty(PrivateKey))
                {
                    throw new InvalidOperationException("The wallet has no private key.");
                }

                LedgerKey created = LedgerKey.FromUncheckedKeyPair(PublicKey, PrivateKey);
                LedgerKey? first = Interlocked.CompareExchange(ref _key, created, null);
                if (first == null)
                {
                    return created;
                }

                // Another thread was faster: everyone gets the same object, and this copy of the key goes.
                created.Dispose();
                return first;
            }
        }

        /// <summary>
        /// The one place a wallet turns a signing preimage into a signature, so that a byte-held key
        /// goes through the same routing and encoding as a string one.
        /// </summary>
        private string SignBytes(byte[] message) =>
            _signBytes != null ? _signBytes(message) : XrplKeypairs.Sign(message, this.PrivateKey);

        /// <summary>
        /// Generates a new Wallet using a generated seed.
        /// </summary>
        /// <param name="algorithm">The digital signature algorithm to generate an address for.</param>
        /// <returns>A new Wallet derived from a generated seed.</returns>
        public static XrplWallet Generate(string algorithm = Ed25519)
        {
            string seed = XrplKeypairs.GenerateSeed(null, algorithm);
            return XrplWallet.FromSeed(seed, null, algorithm);
        }
        /// <summary>
        /// Derives a wallet from a seed.
        /// </summary>
        /// <param name="seed">A string used to generate a keypair (publicKey/privateKey) to derive a wallet.</param>
        /// <param name="algorithm">The digital signature algorithm to generate an address for.</param>
        /// <param name="masterAddress">Include if a Wallet uses a Regular Key Pair. It must be the master address of the account.</param>
        /// <returns>A Wallet derived from a seed.</returns>
        public static XrplWallet FromSeed(string seed, string? masterAddress = null, string? algorithm = null)
        {
            return FromDerived(KeyDerivation.FromSeed(seed, algorithm), masterAddress);
        }

        /// <summary>
        /// Creates a new instance of the XrplWallet class using the specified private key and an optional master
        /// address.
        /// </summary>
        /// <remarks>The method derives the public key from the provided private key using XRPL keypair
        /// functionality. Supplying an invalid private key will result in an exception during wallet creation. Ensure
        /// that the private key is valid and securely managed.</remarks>
        /// <param name="privateKey">The private key used to derive the wallet's public key. Must be a valid XRPL private key format and should
        /// be kept secure.</param>
        /// <param name="masterAddress">An optional master address associated with the wallet. If provided, it is used as part of the wallet's
        /// initialization; otherwise, the wallet is initialized without a master address.</param>
        /// <returns>An XrplWallet instance containing the derived public key, the provided private key, and the optional master
        /// address.</returns>
        public static XrplWallet FromPrivateKey(string privateKey, string? masterAddress = null)
        {
            return FromDerived(KeyDerivation.FromPrivateKey(privateKey), masterAddress);
        }

        /// <summary>
        /// An array of random numbers to generate a seed used to derive a wallet.
        /// </summary>
        /// <param name="algorithm">The digital signature algorithm to generate an address for.</param>
        /// <param name="masterAddress">Include if a Wallet uses a Regular Key Pair. It must be the master address of the account.</param>
        /// <returns>A Wallet derived from an entropy.</returns>
        public static XrplWallet FromEntropy(byte[] entropy, string? masterAddress = null, string? algorithm = null)
        {
            return FromDerived(KeyDerivation.FromEntropy(entropy, algorithm ?? XrplWallet.DEFAULT_ALGORITHM), masterAddress);
        }

        /// <summary>Makes the wallet of a mnemonic: BIP-39, or RFC 1751 with the encoding <c>rfc1751</c>.</summary>
        /// <remarks>
        /// <b>Breaking</b>: an RFC 1751 phrase has twelve words, and a shorter one is refused. Of the phrases with 7 to 11 words
        /// about one in four used to pass the check of the decoder and to give the wallet of another account than the one the
        /// twelve words are of. A wallet that was made of such a phrase is reached with the same words and the word <c>A</c>
        /// appended for each missing one.
        /// </remarks>
        /// <exception cref="ArgumentException">An RFC 1751 phrase of 7 to 11 words.</exception>
        public static XrplWallet FromMnemonic(string mnemonic,
            string? masterAddress = null,
            string? derivationPath = null,
            string? encoding = null,
            string? algorithm = null,
            string? passphrase = null)
        {
            return FromDerived(KeyDerivation.FromMnemonic(mnemonic, derivationPath, encoding, algorithm, passphrase), masterAddress);
        }

        /// <summary>
        /// Generates a random BIP-39 mnemonic phrase.
        /// <para>
        /// BIP-39 defines a standard for mnemonic phrases - human-readable word sequences
        /// that encode cryptographic entropy. The words are selected from a standardized
        /// 2048-word English wordlist.
        /// </para>
        /// <para>
        /// The number of words determines the entropy strength:
        /// <list type="bullet">
        ///   <item><description>12 words = 128 bits of entropy (standard)</description></item>
        ///   <item><description>15 words = 160 bits of entropy</description></item>
        ///   <item><description>18 words = 192 bits of entropy</description></item>
        ///   <item><description>21 words = 224 bits of entropy</description></item>
        ///   <item><description>24 words = 256 bits of entropy (maximum)</description></item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="wordCount">The number of words to generate (12, 15, 18, 21, or 24). Default is 12.</param>
        /// <returns>An array of mnemonic words.</returns>
        /// <exception cref="ArgumentException">Thrown when wordCount is not 12, 15, 18, 21, or 24.</exception>
        /// <remarks>
        /// Reference: https://github.com/bitcoin/bips/blob/master/bip-0039.mediawiki
        /// </remarks>
        /// <example>
        /// <code>
        /// // Generate 12-word mnemonic (default)
        /// string[] words12 = XrplWallet.GenerateMnemonic();
        /// 
        /// // Generate 24-word mnemonic for maximum security
        /// string[] words24 = XrplWallet.GenerateMnemonic(24);
        /// 
        /// // Create wallet from mnemonic
        /// var wallet = XrplWallet.FromMnemonic(string.Join(" ", words24));
        /// </code>
        /// </example>
        public static string[] GenerateMnemonic(int wordCount = 12)
        {
            WordCount nbWordCount = wordCount switch
            {
                12 => WordCount.Twelve,
                15 => WordCount.Fifteen,
                18 => WordCount.Eighteen,
                21 => WordCount.TwentyOne,
                24 => WordCount.TwentyFour,
                _ => throw new ArgumentException(
                    $"Invalid word count: {wordCount}. Must be one of: 12, 15, 18, 21, 24.",
                    nameof(wordCount))
            };

            var mnemonic = new Mnemonic(Wordlist.English, nbWordCount);
            return mnemonic.Words;
        }

        /// <summary>
        /// The 2048 words of the BIP-39 English wordlist, in the order of the standard: the position of a word is its number.
        /// The list is read-only.
        /// </summary>
        public static IReadOnlyList<string> EnglishMnemonicWords => Bip39EnglishWords.Words;

        /// <summary>
        /// Validates whether a word exists in the BIP-39 English wordlist.
        /// <para>
        /// The BIP-39 standard defines a fixed set of 2048 English words used for mnemonic phrases.
        /// This method checks if a given word is present in that wordlist.
        /// Use this for real-time validation as the user types each word.
        /// </para>
        /// </summary>
        /// <param name="word">The word to validate (case-insensitive).</param>
        /// <returns><c>true</c> if the word exists in the BIP-39 English wordlist; otherwise, <c>false</c>.</returns>
        /// <remarks>
        /// Note: In BIP-39, any valid word can appear at any position in the mnemonic.
        /// Position-level correctness can only be verified via checksum validation
        /// after all words have been entered (see <see cref="ValidateMnemonicChecksum"/>).
        /// <para>Reference: https://github.com/bitcoin/bips/blob/master/bip-0039.mediawiki</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// bool valid = XrplWallet.ValidateMnemonicWord("abandon"); // true
        /// bool invalid = XrplWallet.ValidateMnemonicWord("xyz123"); // false
        /// </code>
        /// </example>
        public static bool ValidateMnemonicWord(string word)
        {
            if (string.IsNullOrWhiteSpace(word))
                return false;

            string normalized = word.Trim().ToLowerInvariant();
            if (Bip39EnglishWords.Contains(normalized))
                return true;

            // NBitcoin compares in the NFKD form, which can turn other text, such as full-width letters, into a word of the
            // list. ASCII text is its own NFKD form.
            return !Ascii.IsValid(normalized) && Wordlist.English.WordExists(normalized, out _);
        }

        /// <summary>
        /// Suggests BIP-39 words similar to the given input for autocomplete and typo correction.
        /// <para>
        /// Returns matching words in priority order: exact prefix matches first (sorted alphabetically),
        /// then fuzzy matches by Levenshtein distance (for typo correction).
        /// Duplicates are removed so prefix matches are not repeated in fuzzy results.
        /// </para>
        /// </summary>
        /// <param name="input">The partial or misspelled word to find suggestions for.</param>
        /// <param name="maxSuggestions">Maximum number of suggestions to return. Default is 5.</param>
        /// <returns>
        /// An array of suggested words from the BIP-39 English wordlist, ordered by relevance.
        /// Returns an empty array if input is null or empty.
        /// </returns>
        /// <remarks>
        /// The algorithm uses two strategies:
        /// <list type="number">
        ///   <item><description>Prefix matching: words that start with the input string.</description></item>
        ///   <item><description>Levenshtein distance: words within edit distance 2 of the input (for typo correction).</description></item>
        /// </list>
        /// <para>Reference: https://github.com/bitcoin/bips/blob/master/bip-0039.mediawiki</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// // Prefix matching
        /// string[] suggestions = XrplWallet.SuggestMnemonicWords("aban");
        /// // Returns: ["abandon", "ability", ...] — words starting with "aban"
        ///
        /// // Typo correction
        /// string[] typoFix = XrplWallet.SuggestMnemonicWords("abandonn");
        /// // Returns: ["abandon"] — corrects the typo
        /// </code>
        /// </example>
        public static string[] SuggestMnemonicWords(string input, int maxSuggestions = 5)
        {
            if (string.IsNullOrWhiteSpace(input))
                return Array.Empty<string>();

            string normalized = input.Trim().ToLowerInvariant();
            IReadOnlyList<string> allWords = Bip39EnglishWords.Words;

            var prefixMatches = allWords
                .Where(w => w.StartsWith(normalized, StringComparison.Ordinal))
                .OrderBy(w => w)
                .ToList();

            if (prefixMatches.Count >= maxSuggestions)
                return prefixMatches.Take(maxSuggestions).ToArray();

            var prefixSet = new HashSet<string>(prefixMatches);
            var fuzzyMatches = allWords
                .Where(w => !prefixSet.Contains(w))
                .Select(w => new { Word = w, Distance = LevenshteinDistance(normalized, w) })
                .Where(x => x.Distance <= 2)
                .OrderBy(x => x.Distance)
                .ThenBy(x => x.Word)
                .Select(x => x.Word)
                .ToList();

            var result = new List<string>(prefixMatches);
            result.AddRange(fuzzyMatches);
            return result.Take(maxSuggestions).ToArray();
        }

        private static int LevenshteinDistance(string source, string target)
        {
            if (string.IsNullOrEmpty(source)) return target?.Length ?? 0;
            if (string.IsNullOrEmpty(target)) return source.Length;

            int sourceLength = source.Length;
            int targetLength = target.Length;
            var distance = new int[sourceLength + 1, targetLength + 1];

            for (int i = 0; i <= sourceLength; i++) distance[i, 0] = i;
            for (int j = 0; j <= targetLength; j++) distance[0, j] = j;

            for (int i = 1; i <= sourceLength; i++)
            {
                for (int j = 1; j <= targetLength; j++)
                {
                    int cost = source[i - 1] == target[j - 1] ? 0 : 1;
                    distance[i, j] = Math.Min(
                        Math.Min(distance[i - 1, j] + 1, distance[i, j - 1] + 1),
                        distance[i - 1, j - 1] + cost);
                }
            }

            return distance[sourceLength, targetLength];
        }

        /// <summary>
        /// Validates the checksum of a complete BIP-39 mnemonic phrase.
        /// <para>
        /// In BIP-39, the last word of a mnemonic contains checksum bits derived from the
        /// SHA-256 hash of the entropy. This method verifies that the checksum is correct,
        /// which confirms that all words are valid and in the correct order.
        /// </para>
        /// </summary>
        /// <param name="words">The complete mnemonic phrase as an array of words.</param>
        /// <returns><c>true</c> if the mnemonic has a valid checksum; otherwise, <c>false</c>.</returns>
        /// <remarks>
        /// This method performs three levels of validation:
        /// <list type="number">
        ///   <item><description>Word count: must be 12, 15, 18, 21, or 24.</description></item>
        ///   <item><description>Word validity: all words must exist in one BIP-39 wordlist. A phrase of English words is checked fastest.</description></item>
        ///   <item><description>Checksum: the last word's checksum bits must match the SHA-256 hash of the entropy.</description></item>
        /// </list>
        /// <para>
        /// Call this method after the user has entered all mnemonic words.
        /// For per-word validation during input, use <see cref="ValidateMnemonicWord"/>.
        /// </para>
        /// <para>Reference: https://github.com/bitcoin/bips/blob/master/bip-0039.mediawiki</para>
        /// </remarks>
        /// <example>
        /// <code>
        /// string[] words = { "assault", "rare", "scout", "seed", "design", "extend",
        ///                     "noble", "drink", "talk", "control", "guitar", "quote" };
        /// bool valid = XrplWallet.ValidateMnemonicChecksum(words); // true
        ///
        /// words[11] = "abandon"; // corrupt last word
        /// bool invalid = XrplWallet.ValidateMnemonicChecksum(words); // false
        /// </code>
        /// </example>
        public static bool ValidateMnemonicChecksum(string[] words)
        {
            if (words == null || words.Length == 0)
                return false;

            int count = words.Length;
            if (count != 12 && count != 15 && count != 18 && count != 21 && count != 24)
                return false;

            bool? english = Bip39EnglishWords.HasValidChecksum(words);
            if (english.HasValue)
                return english.Value;

            // Not plain English words: a phrase of another BIP-39 language, which FromMnemonic accepts too, or text that
            // NBitcoin normalizes or splits before it looks the words up.
            string sentence = string.Join(" ", words);
            try
            {
                var mnemo = new Mnemonic(sentence);
                return mnemo.IsValidChecksum;
            }
            catch
            {
                return false;
            }
        }

        private static XrplWallet FromDerived(DerivedKey key, string? masterAddress) =>
            new XrplWallet(key.PublicKey, key.PrivateKey, masterAddress, key.Seed);

        /// <summary>
        /// Creates a Wallet from xumm numbers.
        /// </summary>
        /// <returns>A Wallet from xumm numbers.</returns>
        public static XrplWallet FromXummNumbers(string[] numbers, string algorithm = Secp256k1, string? masterAddress = null)
        {
            return FromDerived(KeyDerivation.FromSecretNumbers(numbers, algorithm ?? XrplWallet.DEFAULT_ALGORITHM), masterAddress);
        }

        /// <summary>
        /// Creates a Wallet from a space-separated secret numbers string.
        /// Accepts formats like "554872 394230 209376 323698 140250 387423 652803 258676".
        /// </summary>
        /// <param name="secretString">Space-separated secret numbers string (8 groups of 6 digits)</param>
        /// <param name="algorithm">The digital signature algorithm to use. Default is secp256k1.</param>
        /// <returns>A Wallet created from the secret numbers.</returns>
        public static XrplWallet FromSecretString(string secretString, string algorithm = Secp256k1)
        {
            return FromDerived(KeyDerivation.FromSecretString(secretString, algorithm ?? XrplWallet.DEFAULT_ALGORITHM), null);
        }

        /// <summary>
        /// Gets the Secret Numbers representation of this wallet's seed.
        /// Returns 8 groups of 6 digits each, where 5 digits are entropy and 1 digit is checksum.
        /// </summary>
        /// <returns>Array of 8 secret number strings, or null if the wallet was not created from a seed.</returns>
        public string[] GetSecretNumbers()
        {
            if (string.IsNullOrEmpty(Seed))
                return null;

            var decoded = XrplCodec.DecodeSeed(Seed);
            return XummExtension.EntropyToSecretNumbers(decoded.Bytes);
        }

        /// <summary>
        /// Gets the Secret Numbers as a formatted string with spaces between groups.
        /// </summary>
        /// <returns>Space-separated secret numbers string, or null if the wallet was not created from a seed.</returns>
        public string GetSecretString()
        {
            var numbers = GetSecretNumbers();
            return numbers != null ? string.Join(" ", numbers) : null;
        }

        /// <summary>
        /// Creates a Wallet from any text.
        /// </summary>
        /// <param name="text">any text to generate wallet</param>
        /// <param name="algorithm">The digital signature algorithm to generate an address for.</param>
        /// <param name="salt">user salt as a password</param>
        /// <param name="caseInsensitive">is case-insensitive</param>
        /// <param name="masterAddress">account master address, will use as account</param>
        /// <param name="kdf">Key Derivation Function</param>
        /// <returns>generated wallet</returns>
        public static XrplWallet FromNormalizedText(
            string text,
            string? salt = null,
            bool caseInsensitive = true,
            string algorithm = null,
            string masterAddress = null,
            TextWalletKdf kdf = TextWalletKdf.Sha256)
        {
            return FromDerived(
                KeyDerivation.FromNormalizedText(text, salt, caseInsensitive, algorithm ?? XrplWallet.DEFAULT_ALGORITHM, kdf),
                masterAddress);
        }

        /// <summary>
        /// Refuses a transaction for Xahau, and one whose memos a node would refuse locally, before it is signed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A signature for Xahau would be valid there, because both networks use the same keys, while the fields
        /// under it are written with the codes of the XRP Ledger.
        /// </para>
        /// <para>
        /// A memo past the limit fails rippled's <c>passesLocalChecks</c>: the transaction is not
        /// relayed, reaches no ledger and costs no fee - but the consumer has by then built,
        /// autofilled and signed it, and the node's answer does not say which field was at fault.
        /// This is the last point where the refusal is still free.
        /// </para>
        /// <para>
        /// Called from every public entry that signs a transaction dictionary rather than from
        /// <see cref="Sign(Dictionary{string, object}, bool, string?)"/> alone, which would not have
        /// been enough: <c>SignAsBatchPart</c>, <c>SignAsSponsor</c> and
        /// <c>SignAsLoanCounterparty</c> each sign on their own, and the SDK's own multi-batch
        /// submission calls the first of them directly. The typed overloads convert and delegate to
        /// these, so guarding the four dictionary ones covers every way in.
        /// </para>
        /// </remarks>
        private static void Guard(Dictionary<string, object> transaction)
        {
            ForeignNetwork.ThrowIfForeign(transaction);
            transaction.TryGetValue("Memos", out object memos);
            MemoRules.Validate(memos);
        }

        /// <summary>
        /// Signs a transaction offline in a stated role, for the one shape where the transaction
        /// does not say which signature this is: a multi-signature entry on a transaction whose
        /// main signature is multi-signed too, or which names both a Sponsor and a Counterparty.
        /// </summary>
        /// <remarks>
        /// Everywhere else the role follows from the transaction and this overload is not needed;
        /// see <see cref="SignatureRole"/>. An overload rather than a fourth optional parameter,
        /// which would be source-compatible but not binary-compatible.
        /// </remarks>
        /// <param name="transaction">A transaction to be signed offline.</param>
        /// <param name="multisign">True to produce a multi-signature entry rather than a single signature.</param>
        /// <param name="signingFor">The signing account (classic or X-address); this wallet's own by default.</param>
        /// <param name="role">Which signature of the transaction this key is producing.</param>
        public SignatureResult Sign(
            Dictionary<string, object> transaction,
            bool multisign,
            string? signingFor,
            SignatureRole role)
        {
            Guard(transaction);

            if (role is SignatureRole.Sponsor)
                return multisign ? SignMulti(transaction, NormalizeClassic(signingFor), role) : SignAsSponsor(transaction);

            if (role is SignatureRole.Counterparty)
                return multisign ? SignMulti(transaction, NormalizeClassic(signingFor), role) : SignAsLoanCounterparty(transaction);

            // The transaction's own signature. A single one is produced directly rather than
            // through the routing above, which would send a wallet the transaction names as its
            // Sponsor or Counterparty to the co-signature path - the opposite of what was asked
            // for. A multi-signature entry keeps that routing, because a Batch inner signer needs
            // it, and carries the role with it: delegating to the overload that has no role would
            // hand the entry back to the inference this argument exists to override.
            return multisign
                ? SignRouted(transaction, true, signingFor, SignatureRole.Transaction)
                : SignPlain(transaction);
        }

        /// <summary>
        /// Signs a transaction offline.
        /// </summary>
        /// <param name="transaction">A transaction to be signed offline.</param>
        /// <param name="multisign">Specify true/false to use multisign or actual address (classic/x-address) to make multisign tx request.</param>
        /// <param name="signingFor"></param>
        /// <returns>A Wallet derived from the seed.</returns>
        /// <exception cref="ValidationException">
        /// When the transaction carries <c>Memos</c> a node would refuse locally - see
        /// <see cref="MemoRules"/>.
        /// </exception>
        public SignatureResult Sign(Dictionary<string, object> transaction, bool multisign = false, string? signingFor = null)
        {
            Guard(transaction);
            return SignRouted(transaction, multisign, signingFor, null);
        }

        /// <summary>
        /// The routing every signature goes through: Batch inner signers, the sponsor and
        /// counterparty co-signature paths, then the multi-signature or single-signature form.
        /// </summary>
        /// <param name="role">
        /// The role stated by the caller, or null to work it out from the transaction.
        /// </param>
        private SignatureResult SignRouted(Dictionary<string, object> transaction, bool multisign, string? signingFor, SignatureRole? role)
        {

            // 1) special case: Batch inner part
            if (string.Equals($"{transaction[nameof(ITransactionCommon.TransactionType)]}", "Batch", StringComparison.OrdinalIgnoreCase))
            {
                var accounts = transaction.GetBatchSignerAccounts();
                var myAccount = signingFor ?? this.ClassicAddress;
                if (!myAccount.Equals(accounts.Root, StringComparison.OrdinalIgnoreCase)
                    && accounts.Raw.Contains(myAccount, StringComparer.OrdinalIgnoreCase))
                {
                    return SignAsBatchPart(transaction, multisign, signingFor);
                }

                // The sponsor of the OUTER batch (spfSponsorFee) co-signs the batch
                // itself with a regular SponsorSignature - it is not a batch signer
                if (!multisign
                    && transaction.TryGetValue("Sponsor", out var outerSponsorObj)
                    && outerSponsorObj is string outerSponsor
                    && string.Equals(outerSponsor, myAccount, StringComparison.OrdinalIgnoreCase))
                {
                    return SignAsSponsor(transaction);
                }

                if (!multisign)
                {
                    VerifyBatchSubmitter(transaction, signingFor, true);
                }
            }
            // 2) XLS-68: when this wallet is the transaction's Sponsor, route to the
            // sponsor co-signature path automatically (same pattern as the Batch
            // inner-signer routing above). Multisig signing is exempt here because
            // the sponsor's own key is not what signs then: the entries come from the
            // sponsor's SignerList, and SignMulti works their role out for itself.
            if (!multisign
                && transaction.TryGetValue("Sponsor", out var sponsorField)
                && sponsorField is string sponsorAddress
                && string.Equals(sponsorAddress, this.ClassicAddress, StringComparison.Ordinal))
            {
                return SignAsSponsor(transaction);
            }

            // 3) XLS-66: when this wallet is a LoanSet's Counterparty (the borrower),
            // route to the counterparty co-signature path automatically.
            if (!multisign
                && string.Equals($"{transaction[nameof(ITransactionCommon.TransactionType)]}", "LoanSet", StringComparison.OrdinalIgnoreCase)
                && transaction.TryGetValue("Counterparty", out var counterpartyField)
                && counterpartyField is string counterpartyAddress
                && string.Equals(counterpartyAddress, this.ClassicAddress, StringComparison.Ordinal))
            {
                return SignAsLoanCounterparty(transaction);
            }

            if (multisign)
            {
                // The SIGNER's address, not the owner's. Convert an X-address if one arrived.
                var signerAccount = NormalizeClassic(signingFor);
                return SignMulti(transaction, signerAccount, role);
            }
            return SignPlain(transaction);
        }

        /// <summary>
        /// The transaction's own single signature, with none of the routing above: this is what
        /// <c>SignatureRole.Transaction</c> asks for, and a wallet that a transaction names as its
        /// Sponsor or Counterparty must be able to reach it.
        /// </summary>
        private SignatureResult SignPlain(Dictionary<string, object> transaction)
        {
            if (transaction.ContainsKey("TxnSignature") || transaction.ContainsKey("Signers"))
            {
                throw new ValidationException("txJSON must not contain `TxnSignature` or `Signers` properties");
            }

            JsonObject txToSignAndEncode = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject();

            // A present inner co-signature (SponsorSignature / CounterpartySignature)
            // was computed over a preimage that already carried the submitter's
            // SigningPubKey — refuse to silently invalidate it
            if (txToSignAndEncode.ContainsKey("SponsorSignature") || txToSignAndEncode.ContainsKey("CounterpartySignature"))
            {
                string existingPubKey = txToSignAndEncode["SigningPubKey"]?.GetValue<string>();
                if (string.IsNullOrEmpty(existingPubKey))
                {
                    throw new ValidationException("The co-signature was made over a multisig submitter form (empty SigningPubKey); a single main signature would invalidate it. Sign with multisign: true instead.");
                }
                if (!string.Equals(existingPubKey, this.PublicKey, StringComparison.Ordinal))
                {
                    throw new ValidationException("Transaction SigningPubKey does not match this wallet; the co-signer signed a different submitter's preimage.");
                }
            }

            txToSignAndEncode["SigningPubKey"] = this.PublicKey;

            string encoded = XrplBinaryCodec.EncodeForSigning(JsonSerializer.Deserialize<Dictionary<string, object>>(txToSignAndEncode.ToJsonString(), XrplJsonOptions.Default));
            string signature = SignBytes(AddressCodec.Utils.FromHex(encoded));
            txToSignAndEncode["TxnSignature"] = signature;

            string serialized = XrplBinaryCodec.Encode(txToSignAndEncode);
            return new SignatureResult(serialized, HashLedger.HashSignedTx(serialized));
        }

        private string NormalizeClassic(string? signingFor)
        {
            string signerAccount = signingFor ?? this.ClassicAddress;
            return SignerUtilities.NormalizeClassicAddress(signerAccount);
        }


        private SignatureResult SignMulti(Dictionary<string, object> transaction, string signerAccount)
            => SignMulti(transaction, signerAccount, null);

        /// <summary>
        /// The prefix a multi-signature entry is signed under.
        /// </summary>
        /// <remarks>
        /// Until fixCleanup3_4_0 an entry was section-agnostic: <c>tx.Signers</c>,
        /// <c>SponsorSignature.Signers</c> and <c>CounterpartySignature.Signers</c> all covered
        /// the same bytes, and which section an entry belonged to was settled when the parts were
        /// composed. Since the amendment the section is part of what is signed, so it has to be
        /// known here.
        /// <para>
        /// It is worked out from the transaction wherever the transaction says it. A main
        /// signature that is itself multi-signed leaves <c>SigningPubKey</c> empty, so a
        /// non-empty one on a transaction naming a Sponsor or a Counterparty means the entry can
        /// only belong to that co-signing side. Two shapes it cannot read, and they end
        /// differently. Both a Sponsor and a Counterparty named on such a transaction is refused,
        /// because either answer would be a guess. A main signature that is multi-signed as well
        /// leaves no marker at all, so the entry is taken as the transaction's own - the common
        /// case - and a signer on a co-signing account's list has to say so through the
        /// <see cref="Sign(Dictionary{string, object}, bool, string?, SignatureRole)"/> overload.
        /// Choosing wrong there is not silent: <see cref="SignatureComposer"/> verifies each
        /// entry against the section it is routed into.
        /// </para>
        /// </remarks>
        private static HashPrefix MultiSigningPrefix(JsonObject txBase, bool coSigningSide, SignatureRole? role)
        {
            bool hasSponsor = txBase["Sponsor"] is not null;
            bool hasCounterparty = txBase["Counterparty"] is not null;

            if (role is SignatureRole.Sponsor)
            {
                if (!hasSponsor)
                    throw new ValidationException("Cannot sign as the sponsor: the transaction names no Sponsor.");
                return HashPrefix.SponsorTransactionMultiSig;
            }

            if (role is SignatureRole.Counterparty)
            {
                if (!hasCounterparty)
                    throw new ValidationException("Cannot sign as the counterparty: the transaction names no Counterparty.");
                return HashPrefix.CounterpartyTransactionMultiSig;
            }

            if (role is SignatureRole.Transaction)
            {
                if (coSigningSide)
                {
                    throw new ValidationException(
                        "The transaction carries a single main signature - SigningPubKey is set - so it has no Signers of its own, " +
                        "and a multi-signature entry on it can only belong to the Sponsor or the Counterparty.");
                }

                return HashPrefix.TransactionMultiSig;
            }

            if (!coSigningSide)
                return HashPrefix.TransactionMultiSig;

            if (hasSponsor && hasCounterparty)
            {
                throw new ValidationException(
                    "The transaction names both a Sponsor and a Counterparty, so a multi-signature entry could belong to either. " +
                    "Pass SignatureRole.Sponsor or SignatureRole.Counterparty to Sign.");
            }

            return hasSponsor ? HashPrefix.SponsorTransactionMultiSig : HashPrefix.CounterpartyTransactionMultiSig;
        }

        private SignatureResult SignMulti(Dictionary<string, object> transaction, string signerAccount, SignatureRole? role)
        {
            // txBase is what finally goes out; it accumulates Signers.
            var txBase = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject();

            // txForSign is the copy used for the preimage: without Signers or TxnSignature.
            // SigningPubKey is part of the multi-signing preimage (startMultiSigningData
            // serialises the outer transaction whole): for a multi-signed primary signature
            // it must be "", but for a sponsored transaction carrying a SINGLE primary
            // signature the sponsor-side signers sign over the sender's pubkey - so there
            // it is kept as it is.
            var txForSign = txBase.DeepClone().AsObject();
            // Sponsor (XLS-68) and LoanSet Counterparty (XLS-66) share the inner
            // co-signature protocol - both co-sign over the submitter's pubkey
            bool sponsoredSingleMain = (txBase["Sponsor"] is not null || txBase["Counterparty"] is not null) &&
                !string.IsNullOrEmpty(txBase["SigningPubKey"]?.GetValue<string>());
            txForSign["SigningPubKey"] = sponsoredSingleMain
                ? txBase["SigningPubKey"]!.GetValue<string>()
                : "";
            txForSign.Remove("TxnSignature");
            txForSign.Remove("Signers");

            string preimageHex = XrplBinaryCodec.EncodeForMultiSigning(
                txForSign,
                signerAccount,
                MultiSigningPrefix(txBase, sponsoredSingleMain, role));
            var preimage = Xrpl.AddressCodec.Utils.FromHex(preimageHex);

            string sig = SignBytes(preimage);

            var existingSigners = txBase["Signers"] as JsonArray;
            var signers = existingSigners != null
                ? JsonNode.Parse(existingSigners.ToJsonString())?.AsArray() ?? new JsonArray()
                : new JsonArray();
            signers.Add(new JsonObject
            {
                ["Signer"] = new JsonObject
                {
                    ["Account"] = signerAccount,
                    ["SigningPubKey"] = this.PublicKey,
                    ["TxnSignature"] = sig
                }
            });

            // CRITICAL: sort Signers by the bytes of Account (shared helper)
            txBase["Signers"] = SignerUtilities.DedupeAndSortSigners(signers);
            // Preserve the submitter's pubkey on sponsored single-main parts so the
            // composed transaction keeps the exact serialization the entries signed
            txBase["SigningPubKey"] = sponsoredSingleMain
                ? txBase["SigningPubKey"]!.GetValue<string>()
                : "";
            txBase.Remove("TxnSignature");
            SignatureObject.OmitEmptyMultisigPubKeys(txBase);

            string blob = XrplBinaryCodec.Encode(txBase);
            return new SignatureResult(blob, HashLedger.HashSignedTx(blob));
        }

        public SignatureResult SignAsBatchPart(IBatch transaction, bool multisign, string? signingFor)
        {
            var json = transaction.ToJson();
            var tx = JsonSerializer.Deserialize<Dictionary<string, object>>(json, XrplJsonOptions.Default)
                         ?? throw new ValidationException("Failed to deserialize tx json");
            return SignAsBatchPart(tx, multisign, signingFor);
        }
        public SignatureResult SignAsBatchPart(Dictionary<string, object> transaction, bool multisign, string? signingFor)
        {
            Guard(transaction);
            VerifyBatchSubmitter(transaction, signingFor, false);

            // 1) Normalise the input into a JsonObject
            var outer = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject()
                ?? throw new ArgumentException("tx is null");

            // 2) Basic "Batch" checks
            var txType = outer["TransactionType"]?.GetValue<string>();
            if (!string.Equals(txType, "Batch", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("TransactionType must be 'Batch'.");

            var innerTransactions = outer["RawTransactions"]?.AsArray()
                ?? throw new ValidationException("Batch transaction must have RawTransactions (array).");

            if (innerTransactions.Count == 0 || innerTransactions.Count > 8)
                throw new ValidationException("Batch.RawTransactions length must be between 1 and 8.");

            var normalizedInners = new List<JsonObject>(innerTransactions.Count);
            // 3) Walk the inner transactions and validate them against XLS-56.
            // The loop is indexed rather than filtered on `n is JsonObject`. Such an element cannot
            // reach here today - VerifyBatchSubmitter runs GetBatchSignerAccounts first, which
            // refuses it - so this cannot fire; it is kept because a silent skip is the wrong thing
            // to leave behind should that order ever change, and because every other malformed
            // input in this loop is refused rather than dropped.
            for (int i = 0; i < innerTransactions.Count; i++)
            {
                JsonObject item = innerTransactions[i] as JsonObject
                    ?? throw new ValidationException($"Batch.RawTransactions[{i}] must be an object.");

                var innerTx = item["RawTransaction"]?.AsObject()
                              ?? throw new ValidationException("RawTransaction must be an object.");
                // TransactionType is required, and must not be Batch
                var innerType = innerTx["TransactionType"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(innerType))
                    throw new ValidationException("Inner RawTransaction.TransactionType is required.");
                if (string.Equals(innerType, "Batch", StringComparison.OrdinalIgnoreCase))
                    throw new ValidationException("Nested Batch is not allowed.");

                // Forbidden fields
                if (innerTx["TxnSignature"] != null || innerTx["Signers"] != null || innerTx["LastLedgerSequence"] != null)
                    throw new ValidationException("Inner tx must NOT contain TxnSignature, Signers or LastLedgerSequence.");

                // Fee, if present, must be exactly "0"
                if (innerTx["Fee"] != null && innerTx["Fee"]?.GetValue<string>() != "0")
                    throw new ValidationException("Inner tx Fee must be string \"0\" when present.");

                // SigningPubKey, if present, must be exactly ""
                if (innerTx["SigningPubKey"] != null && innerTx["SigningPubKey"]?.GetValue<string>() != "")
                    throw new ValidationException("Inner tx SigningPubKey must be empty string when present.");

                // Normalise for the txid computation (Fee="0", SigningPubKey="", + tfInnerBatchTxn).
                // The normalised form has to go back into `outer`: the blob is encoded from it
                // further down, while the batch preimage commits to the txIDs computed here. Were
                // the two to diverge, the signature would attest to transactions the blob does not
                // carry.
                JsonObject normalizedInner = innerTx.NormalizeInnerTransaction();
                item["RawTransaction"] = normalizedInner;
                normalizedInners.Add(normalizedInner);
            }


            // 4) Compute the txIDs of the normalised inner transactions
            var txIds = normalizedInners.Select(BatchNormalizer.ComputeInnerTxId).ToList();


            // 5) Flags of the outer batch
            uint flags = 0;
            var fTok = outer["Flags"];
            if (fTok != null)
            {
                if (fTok is JsonValue fVal && fVal.TryGetValue<long>(out var fLong)) flags = (uint)fLong;
                else if (fTok is JsonValue fStr && fStr.TryGetValue<string>(out var fStrVal) && uint.TryParse(fStrVal, out var u)) flags = u;
                outer["Flags"] = flags;
            }

            // 5.1) The outer batch's Account and Sequence are part of the batch preimage (BatchV1_1)
            var outerAccount = outer["Account"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(outerAccount))
                throw new ValidationException("Batch transaction must have Account.");

            uint? sequence = ReadUInt32(outer["Sequence"]);
            uint? ticketSequence = ReadUInt32(outer["TicketSequence"]);
            if (sequence == null && outer["Sequence"] != null)
                throw new ValidationException("Batch Sequence must be an unsigned 32-bit integer.");
            if (ticketSequence == null && outer["TicketSequence"] != null)
                throw new ValidationException("Batch TicketSequence must be an unsigned 32-bit integer.");

            uint outerSequence;
            if (sequence is > 0)
            {
                outerSequence = sequence.Value;
            }
            else if (ticketSequence != null)
            {
                // rippled builds the preimage from STTx::getSeqProxy().value(), which is the
                // ticket number when Sequence is 0. The serialised blob still carries Sequence 0,
                // which a ticketed transaction requires.
                outerSequence = ticketSequence.Value;
                outer["Sequence"] = 0u;
            }
            else if (sequence != null)
            {
                outerSequence = sequence.Value;
            }
            else
            {
                throw new ValidationException("Batch transaction must have Sequence (run Autofill first) or TicketSequence.");
            }

            // 6) Signing (both modes build the same batch preimage)
            // batch-preimage = BCH\0 || outerAccount(20) || outerSequence(4) || Flags(4) || Count(4) || txID[0..N-1]
            byte[] preimage = XrplBinaryCodec.EncodeForSigningBatch(outerAccount, outerSequence, flags, txIds);
            if (!multisign)
            {
                var accountFor = NormalizeClassic(signingFor);

                // MULTI-ACCOUNT: the participant's signature over the batch preimage plus that
                // BatchSigner's AccountID (rippled's finishMultiSigningData(batchSigner.Account, msg)).
                var batchSignerAccountId = Xrpl.AddressCodec.XrplCodec.DecodeAccountID(accountFor);
                var signData = new byte[preimage.Length + batchSignerAccountId.Length];
                Buffer.BlockCopy(preimage, 0, signData, 0, preimage.Length);
                Buffer.BlockCopy(batchSignerAccountId, 0, signData, preimage.Length, batchSignerAccountId.Length);

                string signature = SignBytes(signData);

                var existingBatchSigners = outer["BatchSigners"] as JsonArray;
                var batchSigners = existingBatchSigners != null
                    ? JsonNode.Parse(existingBatchSigners.ToJsonString())?.AsArray() ?? new JsonArray()
                    : new JsonArray();

                var signerObj = new JsonObject
                {
                    ["Account"] = accountFor,
                    ["SigningPubKey"] = this.PublicKey,
                    ["TxnSignature"] = signature
                    // For a multi-signature under THIS SAME account, replace the pair above with "Signers": [ { Signer{Account,SigningPubKey,TxnSignature} }, ... ]
                    // A nested Signer signs a longer preimage than the single form above:
                    // batch-preimage + BatchSigner.Account(20) + that signer's own account ID(20).
                };
                batchSigners.Add(new JsonObject { ["BatchSigner"] = signerObj });

                // Sort BatchSigners and the nested Signers by account id, as XRPL does
                outer["BatchSigners"] = BatchSigningHelper.SortBatchSigners(batchSigners);

                // An outer Batch that carries BatchSigners takes an empty SigningPubKey and NO TxnSignature
                //outer["SigningPubKey"] = "";
                //outer.Remove("TxnSignature");
            }
            else
            {
                // === MULTI-SIG under one BatchSigner.Account via Signers[] ===

                if (string.IsNullOrWhiteSpace(signingFor))
                {
                    throw new ValidationException("Batch inner multisign requires signingFor = owner account (RawTransaction.Account).");
                }

                var ownerAccount = Xrpl.AddressCodec.XrplCodec.IsValidClassicAddress(signingFor)
                    ? signingFor
                    : XrplAddressCodec.XAddressToClassicAddress(signingFor).ClassicAddress;

                // For inner multi-signing (BatchSigner.Signers[]) under XLS-56 / BatchV1_1:
                // data = batch-preimage + BatchSigner.Account(20) + signer's account ID(20)
                // (in rippled: serializeBatch -> addBitString(batchSignerAccount) -> finishMultiSigningData(signerAccount))
                var ownerAccountId = Xrpl.AddressCodec.XrplCodec.DecodeAccountID(ownerAccount);
                var signerAccountId = Xrpl.AddressCodec.XrplCodec.DecodeAccountID(this.ClassicAddress);
                var fullPreimage = new byte[preimage.Length + ownerAccountId.Length + signerAccountId.Length];
                Buffer.BlockCopy(preimage, 0, fullPreimage, 0, preimage.Length);
                Buffer.BlockCopy(ownerAccountId, 0, fullPreimage, preimage.Length, ownerAccountId.Length);
                Buffer.BlockCopy(signerAccountId, 0, fullPreimage, preimage.Length + ownerAccountId.Length, signerAccountId.Length);

                var sig = SignBytes(fullPreimage);

                // Fetch or create the BatchSigner for ownerAccount
                var existingBatchSigners = outer["BatchSigners"] as JsonArray;
                var batchSigners = existingBatchSigners != null
                    ? JsonNode.Parse(existingBatchSigners.ToJsonString())?.AsArray() ?? new JsonArray()
                    : new JsonArray();
                var bs = BatchSigningHelper.FindOrCreateBatchSigner(batchSigners, ownerAccount);

                // Convert the single form into the multi-signature form, if needed
                if (bs["Signers"] == null)
                {
                    bs.Remove("SigningPubKey");
                    bs.Remove("TxnSignature");
                    bs["Signers"] = new JsonArray();
                }

                // Add the current signer
                var signersArr = bs["Signers"]!.AsArray();
                var signerEntry = new JsonObject
                {
                    ["Signer"] = new JsonObject
                    {
                        ["Account"] = this.ClassicAddress,   // the SIGNER's account specifically, from the local wallet
                        ["SigningPubKey"] = this.PublicKey,
                        ["TxnSignature"] = sig
                    }
                };

                // Guard against duplicates, by the triple Account|SigningPubKey|TxnSignature
                static string KeyOf(JsonObject se)
                {
                    var so = se["Signer"]!.AsObject();
                    return $"{so["Account"]?.GetValue<string>()}|{so["SigningPubKey"]?.GetValue<string>()}|{so["TxnSignature"]?.GetValue<string>()}";
                }
                var seen = new HashSet<string>(
                    signersArr.Where(n => n is JsonObject).Select(n => KeyOf(n!.AsObject())),
                    StringComparer.Ordinal);
                if (seen.Add(KeyOf(signerEntry)))
                    signersArr.Add(signerEntry);

                // Canonical sort of both Signers and BatchSigners
                outer["BatchSigners"] = BatchSigningHelper.SortBatchSigners(batchSigners);

                // Root left unsigned
                //outer["SigningPubKey"] = "";
                //outer.Remove("TxnSignature");
            }
            // 9) Serialisation and hash
            string signedHex = XrplBinaryCodec.Encode(outer);
            string txHash = HashLedger.HashSignedTx(signedHex);
            var txRes = XrplBinaryCodec.Decode(signedHex);

            return new SignatureResult(signedHex, txHash);
        }

        private void VerifyBatchSubmitter(Dictionary<string, object> transaction, string? signingFor, bool allowRoot)
        {
            var status = transaction.GetBatchSignStatus();
            var me = NormalizeClassic(signingFor);

            // 3. Check whether this account is supposed to sign at all
            bool isRoot = status.Root.Equals(me, StringComparison.OrdinalIgnoreCase);
            bool isInner = status.InnerRequired.Contains(me, StringComparer.OrdinalIgnoreCase);

            if (isRoot && !allowRoot)
            {
                // My account is not one of the owners in Batch/RawTransactions
                throw new UnauthorizedAccessException($"root account must submit top level of this batch tx");
            }
            if (!isInner && !isRoot)
            {
                // My account is not one of the owners in Batch/RawTransactions
                throw new UnauthorizedAccessException($"{me} account has no access to submit this batch tx");
            }
            if (isInner)
            {
                // An inner OWNER account already being "signed" does NOT mean another multi-signer cannot be added.
                // Only a repeat of the same signer (this.ClassicAddress) for that owner is refused.
                if (!status.InnerMissing.Contains(me))
                {
                    try
                    {
                        var outer = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject();
                        var batchSigners = outer?["BatchSigners"] as JsonArray;

                        if (batchSigners != null)
                        {
                            // Find the BatchSigner for owner = me
                            foreach (var w in batchSigners.Where(n => n is JsonObject).Select(n => n!.AsObject()))
                            {
                                var bs = w["BatchSigner"]?.AsObject() ?? w;
                                var acc = bs["Account"]?.GetValue<string>();
                                if (!string.Equals(acc, me, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                var signersArr = bs["Signers"] as JsonArray;
                                if (signersArr == null)
                                    break; // single-sig BatchSigner: a repeat is refused

                                // Check whether this signer has already signed for that owner
                                var signerMe = NormalizeClassic(this.ClassicAddress);
                                var already = signersArr
                                    .Where(n => n is JsonObject).Select(n => n!.AsObject())
                                    .Select(x => x["Signer"]?["Account"]?.GetValue<string>())
                                    .Where(x => !string.IsNullOrWhiteSpace(x))
                                    .Any(x => string.Equals(NormalizeClassic(x!), signerMe, StringComparison.OrdinalIgnoreCase));

                                if (!already)
                                {
                                    // The owner has a BatchSigner already, but this signer has not taken part - allow it to continue
                                    return;
                                }

                                // this signer has already signed for that owner
                                throw new UnauthorizedAccessException($"{me} account already submit this batch tx");
                            }
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        throw;
                    }
                    catch
                    {
                        // If the JSON turns out malformed, failing as before is the better answer
                    }

                    // Old behaviour, when it could not be shown that this is merely a second multi-signer
                    throw new UnauthorizedAccessException($"{me} account already submit this batch tx");
                }
            }

        }

        /// <summary>
        /// Signs a transaction offline.
        /// </summary>
        /// <param name="tx">A transaction to be signed offline.</param>
        /// <param name="multisign">Specify true/false to use multisign or actual address (classic/x-address) to make multisign tx request.</param>
        /// <param name="signingFor"></param>
        /// <returns>A Wallet derived from the seed.</returns>
        public SignatureResult Sign(ITransactionRequest tx, bool multisign = false, string? signingFor = null)
        {
            Dictionary<string, object> txJson = JsonSerializer.Deserialize<Dictionary<string, object>>(tx.ToJson(), XrplJsonOptions.Default);
            return Sign(txJson, multisign, signingFor);
        }

        /// <summary>
        /// Signs a transaction offline in a stated role: the typed counterpart of
        /// <see cref="Sign(Dictionary{string, object}, bool, string?, SignatureRole)"/>, for the one
        /// shape where the transaction does not say which of its signatures this is.
        /// </summary>
        /// <param name="tx">A transaction to be signed offline.</param>
        /// <param name="multisign">True to produce a multi-signature entry rather than a single signature.</param>
        /// <param name="signingFor">The signing account (classic or X-address); this wallet's own by default.</param>
        /// <param name="role">Which signature of the transaction this key is producing.</param>
        public SignatureResult Sign(ITransactionRequest tx, bool multisign, string? signingFor, SignatureRole role)
        {
            Dictionary<string, object> txJson = JsonSerializer.Deserialize<Dictionary<string, object>>(tx.ToJson(), XrplJsonOptions.Default);
            return Sign(txJson, multisign, signingFor, role);
        }

        /// <summary>
        /// Verifies a signed transaction offline.
        /// </summary>
        /// <param name="signedTransaction">A signed transaction (hex string of signTransaction result) to be verified offline.</param>
        /// <returns>Returns true if a signedTransaction is valid.</returns>
        public bool VerifyTransaction(string signedTransaction)
        {
            JsonNode txNode = XrplBinaryCodec.Decode(signedTransaction);
            Dictionary<string, object> txDict = JsonSerializer.Deserialize<Dictionary<string, object>>(txNode.ToJsonString(), XrplJsonOptions.Default);
            string messageHex = XrplBinaryCodec.EncodeForSigning(txDict);
            string signature = txNode["TxnSignature"]?.GetValue<string>();
            return XrplKeypairs.Verify(messageHex.FromHex(), signature, this.PublicKey);
        }

        public string GetXAddress(uint tag, bool isTestnet = false)
        {
            return XrplAddressCodec.ClassicAddressToXAddress(this.ClassicAddress, tag, isTestnet);
        }

        public string ComputeSignature(Dictionary<string, object> transaction, string privateKey, string? signAs = null)
        {
            ForeignNetwork.ThrowIfForeign(transaction);
            string encoded = XrplBinaryCodec.EncodeForSigning(transaction);
            return XrplKeypairs.Sign(AddressCodec.Utils.FromHex(encoded), privateKey);
        }

        /// <summary>
        /// Signs a LoanSet transaction as its counterparty: the <c>Counterparty</c> account, or the
        /// LoanBroker's owner when that field is omitted. The counterparty is the borrower when the
        /// broker owner submits, and the broker owner when the borrower submits.
        /// Computes the signing preimage and adds CounterpartySignature (inner STObject
        /// with this wallet's SigningPubKey and TxnSignature).
        ///
        /// Used in V2 (parallel) and V3 (sequential) signing flows:
        ///
        /// <b>V3 (sequential) — counterparty signs first, passes to the submitter:</b>
        /// <code>
        /// var withCounterparty = counterpartyWallet.SignAsLoanCounterparty(preparedTx);
        /// var final = LoanSigningHelper.SubmitterSign(withCounterparty.TxBlob, submitterWallet);
        /// await client.SubmitRequest(final.TxBlob);
        /// </code>
        /// <c>SubmitterSign</c> stays at the blob level, stripping the co-signature to compute the
        /// preimage and restoring it afterwards. Decoding the blob with
        /// <see cref="SignatureResult.GetTx"/> keeps the co-signature in
        /// <see cref="ILoanSet.CounterpartySignature"/>, and the submitter's <c>Sign</c> of that
        /// typed transaction produces the same blob.
        ///
        /// <b>V2 (parallel) — both sign independently, then combine:</b>
        /// <code>
        /// var counterpartySig = counterpartyWallet.SignAsLoanCounterparty(preparedTx);
        /// var submitterSig = submitterWallet.Sign(preparedTx);
        /// var combined = LoanSigningHelper.CombineLoanSignatures(submitterSig.TxBlob, counterpartySig.TxBlob);
        /// </code>
        /// </summary>
        /// <param name="transaction">Prepared LoanSet transaction (must have SigningPubKey set to the submitter's key).</param>
        /// <returns>SignatureResult with CounterpartySignature added (no TxnSignature yet).</returns>
        public SignatureResult SignAsLoanCounterparty(ITransactionRequest transaction)
        {
            Dictionary<string, object> txDict = JsonSerializer.Deserialize<Dictionary<string, object>>(
                transaction.ToJson(), XrplJsonOptions.Default);
            return SignAsLoanCounterparty(txDict);
        }

        /// <summary>
        /// Signs a LoanSet transaction as its counterparty (<c>Counterparty</c>, or the broker owner when omitted).
        /// </summary>
        public SignatureResult SignAsLoanCounterparty(Dictionary<string, object> transaction)
        {
            Guard(transaction);

            JsonObject tx = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject()
                ?? throw new ValidationException("Failed to serialize transaction to JSON");

            string txType = tx["TransactionType"]?.GetValue<string>();
            if (!string.Equals(txType, "LoanSet", StringComparison.OrdinalIgnoreCase))
                throw new ValidationException($"SignAsLoanCounterparty requires TransactionType=LoanSet, got: {txType}");

            // The submitter's SigningPubKey is part of what the counterparty signs
            string submitterSigningPubKey = tx["SigningPubKey"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(submitterSigningPubKey))
                throw new ValidationException("LoanSet must include the submitter's SigningPubKey before counterparty signing.");

            // Remove existing signatures but keep the submitter's SigningPubKey
            tx.Remove("CounterpartySignature");
            tx.Remove("TxnSignature");

            // The counterparty's preimage: the same transaction as the submitter's, under its own prefix
            byte[] signingBytes = LoanSigningHelper.GetCounterpartyPreimage(tx);

            // Sign the preimage with this wallet's key
            string sig = SignBytes(signingBytes);

            // Add CounterpartySignature
            tx["CounterpartySignature"] = SignatureObject.Single(this.PublicKey, sig).ToJsonObject();

            // Encode (without the submitter's TxnSignature — partially signed)
            string txBlob = XrplBinaryCodec.Encode(tx);
            string txHash = HashLedger.HashSignedTx(txBlob);
            return new SignatureResult(txBlob, txHash);
        }

        /// <summary>
        /// Signs a sponsored transaction as the sponsor (XLS-68).
        /// Computes the signing preimage and adds SponsorSignature (inner STObject
        /// with this wallet's SigningPubKey and TxnSignature over the sponsor preimage, which
        /// since fixCleanup3_4_0 is not the one the submitter signs). The transaction must carry
        /// Sponsor = this wallet's address.
        ///
        /// <b>V3 (sequential) — sponsor signs first, passes to submitter:</b>
        /// <code>
        /// var withSponsor = sponsorWallet.SignAsSponsor(preparedTx);
        /// var final = SponsorSigningHelper.SubmitterSign(withSponsor.TxBlob, submitterWallet);
        /// </code>
        ///
        /// <b>V2 (parallel) — both sign independently, then combine:</b>
        /// <code>
        /// var sponsorSig = sponsorWallet.SignAsSponsor(preparedTx);
        /// var submitterSig = submitterWallet.Sign(preparedTx);
        /// var combined = SponsorSigningHelper.CombineSponsorSignatures(submitterSig.TxBlob, sponsorSig.TxBlob);
        /// </code>
        /// </summary>
        /// <param name="transaction">Prepared transaction with Sponsor/SponsorFlags and the submitter's SigningPubKey set.</param>
        /// <returns>SignatureResult with SponsorSignature added (no TxnSignature yet).</returns>
        public SignatureResult SignAsSponsor(ITransactionRequest transaction)
        {
            Dictionary<string, object> txDict = JsonSerializer.Deserialize<Dictionary<string, object>>(
                transaction.ToJson(), XrplJsonOptions.Default);
            return SignAsSponsor(txDict);
        }

        /// <summary>
        /// Signs a sponsored transaction as the sponsor (XLS-68).
        /// </summary>
        public SignatureResult SignAsSponsor(Dictionary<string, object> transaction)
        {
            Guard(transaction);

            JsonObject tx = JsonNode.Parse(JsonSerializer.Serialize(transaction, XrplJsonOptions.Default))?.AsObject()
                ?? throw new ValidationException("Failed to serialize transaction to JSON");

            SponsorSigningHelper.VerifySponsorMatches(tx, this);

            // The submitter's SigningPubKey must be present — the sponsor signs the same
            // preimage. An empty value is legal: it is the protocol marker of a
            // multisig main signature (tx.Signers), and the sponsor co-signs over it.
            if (tx["SigningPubKey"] is null)
                throw new ValidationException("Sponsored transaction must include the submitter SigningPubKey (empty for a multisig submitter) before sponsor signing.");

            tx.Remove("SponsorSignature");
            tx.Remove("TxnSignature");

            byte[] signingBytes = SponsorSigningHelper.GetSponsorPreimage(tx);
            string sig = SignBytes(signingBytes);

            tx["SponsorSignature"] = SignatureObject.Single(this.PublicKey, sig).ToJsonObject();

            string txBlob = XrplBinaryCodec.Encode(tx);
            string txHash = HashLedger.HashSignedTx(txBlob);
            return new SignatureResult(txBlob, txHash);
        }

        /// <summary>
        /// Merges several partially signed Batch transactions (txBlob in hex) into one final blob.
        /// Conditions:
        ///  - Every input blob must be a Batch and carry an IDENTICAL body, apart from SigningPubKey/TxnSignature/BatchSigners/Signers.
        ///  - BatchSigners and root Signers are both merged. Where the inputs carry no root Signers, an identical outer signature is carried over, whether or not there are BatchSigners.
        ///  - BatchSigners are sorted by Account; the nested Signers by Signer.Account.
        /// </summary>
        public static SignatureResult CombineBatchSigners(params string[] txBlobs)
        {
            if (txBlobs == null || txBlobs.Length == 0)
                throw new ArgumentException("No tx blobs provided.");
            if (txBlobs.Length == 1)
            {
                var single = txBlobs[0];
                ForeignNetwork.ThrowIfForeignBlob(single);
                return new SignatureResult(single, HashLedger.HashSignedTx(single));
            }

            // Canonicalise the body: drop *every* signature (outer + inner + multisign)
            static JsonObject Canonicalize(JsonObject x)
            {
                var c = x.DeepClone().AsObject();
                c.Remove("TxnSignature");
                c.Remove("SigningPubKey");
                c.Remove("BatchSigners");
                c.Remove("Signers");
                return c;
            }

            // ---------- 1) decode + sanity ----------

            var decoded = txBlobs.Select(DecodeToObject).ToList();
            foreach (var o in decoded)
            {
                ForeignNetwork.ThrowIfForeign(o);
                var tt = o["TransactionType"]?.GetValue<string>();
                if (!string.Equals(tt, "Batch", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("All blobs must be Batch transactions.");
            }

            // ---------- 2) check that the bodies are identical, signatures aside ----------

            var baseCanon = Canonicalize(decoded[0]);
            for (int i = 1; i < decoded.Count; i++)
            {
                if (!JsonNode.DeepEquals(baseCanon, Canonicalize(decoded[i])))
                    throw new InvalidOperationException("Incompatible Batch bodies. All inputs must have identical non-signing fields.");
            }

            // ---------- 3) base for the result ----------

            var combined = decoded[0].DeepClone().AsObject();
            combined.Remove("BatchSigners");
            combined.Remove("Signers");
            combined.Remove("TxnSignature");
            combined.Remove("SigningPubKey");

            // ---------- 4) collect and merge BatchSigners (inner signatures) ----------

            var byAccount = new Dictionary<string, JsonObject>(StringComparer.Ordinal); // Account -> BatchSigner object

            foreach (var outer in decoded)
            {
                var arr = outer["BatchSigners"] as JsonArray;
                if (arr == null) continue;

                foreach (var w in arr.Where(n => n is JsonObject).Select(n => n!.AsObject()))
                {
                    var bs = w["BatchSigner"]?.AsObject() ?? w;
                    var accRaw = bs["Account"]?.GetValue<string>() ?? throw new InvalidOperationException("BatchSigner missing Account.");

                    var acc = SignerUtilities.NormalizeClassicAddress(accRaw);
                    bs["Account"] = acc; // normalise

                    if (!byAccount.TryGetValue(acc, out var existing))
                    {
                        byAccount[acc] = bs.DeepClone().AsObject();
                    }
                    else
                    {
                        // A BatchSigner for this account exists already -> merge
                        BatchSigningHelper.MergeBatchSigner(existing, bs);
                    }
                }
            }

            // Each BatchSigner may itself carry a multi-signature (Signers[])
            // Dedupe those inner Signers and sort them by AccountID
            foreach (var kvp in byAccount.ToList())
            {
                var bs = kvp.Value;
                var signersArr = bs["Signers"] as JsonArray;
                if (signersArr == null || signersArr.Count == 0)
                    continue;

                bs["Signers"] = SignerUtilities.DedupeAndSortSigners(signersArr);
            }

            // Gather into the wrapping array
            var mergedBatchSignersArr = new JsonArray(byAccount.Values.Select(v => (JsonNode)new JsonObject { ["BatchSigner"] = v }).ToArray());
            combined["BatchSigners"] = BatchSigningHelper.SortBatchSigners(mergedBatchSignersArr);

            // ---------- 5) collect and merge the root Signers (top-level multisign) ----------

            var allRootSigners = new List<JsonNode>();

            foreach (var outer in decoded)
            {
                if (outer["Signers"] is not JsonArray arr) continue;
                foreach (var it in arr)
                {
                    if (it is JsonObject itObj)
                        allRootSigners.Add(itObj.DeepClone());
                }
            }

            if (allRootSigners.Count > 0)
            {
                // dedupe and sort root Signers using helper
                var sortedRootSigners = SignerUtilities.DedupeAndSortSigners(new JsonArray(allRootSigners.ToArray()));
                combined["Signers"] = sortedRootSigners;

                // The XRPL rule for multisign: SigningPubKey = "", no TxnSignature
                combined["SigningPubKey"] = "";
                combined.Remove("TxnSignature");
            }
            else
            {
                // 6) Outer signature: blobs carrying neither TxnSignature nor SigningPubKey take
                // no part; the first pair found is kept, and a later pair that differs from it is
                // a conflict. Applies whether or not BatchSigners are present.
                string? outSig = null, outPub = null;
                bool gotOuter = false;

                foreach (var o in decoded)
                {
                    var s = o["TxnSignature"]?.GetValue<string>();
                    var p = o["SigningPubKey"]?.GetValue<string>();

                    if (string.IsNullOrEmpty(s) && string.IsNullOrEmpty(p))
                        continue;

                    if (!gotOuter)
                    {
                        gotOuter = true;
                        outSig = s;
                        outPub = p;
                        continue;
                    }

                    if (!string.Equals(outSig, s, StringComparison.Ordinal) ||
                        !string.Equals(outPub, p, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Conflicting outer signatures across inputs.");
                    }
                }

                if (gotOuter)
                {
                    if (!string.IsNullOrEmpty(outPub))
                        combined["SigningPubKey"] = outPub!;
                    if (!string.IsNullOrEmpty(outSig))
                        combined["TxnSignature"] = outSig!;
                }
                else
                {
                    combined.Remove("SigningPubKey");
                    combined.Remove("TxnSignature");
                }
            }

            // ---------- 7) encode + hash ----------

            // Parts made before rippled 3.5.0 carry an empty SigningPubKey on a multi-signed BatchSigner
            SignatureObject.OmitEmptyMultisigPubKeys(combined);
            string signedHex = XrplBinaryCodec.Encode(combined);
            string txHash = HashLedger.HashSignedTx(signedHex);
            return new SignatureResult(signedHex, txHash);
        }

        /// <summary>Decodes a hex blob into a JsonObject.</summary>
        private static JsonObject DecodeToObject(string blobHex)
        {
            JsonNode dec = XrplBinaryCodec.Decode(blobHex);
            return dec.AsObject();
        }

        /// <summary>
        /// Reads a UInt32 field written as a JSON number or a decimal string. Returns null when the
        /// field is absent or holds anything else, including a number outside the UInt32 range.
        /// </summary>
        private static uint? ReadUInt32(JsonNode node)
        {
            if (node is not JsonValue value)
                return null;
            // A node built in code holds its CLR type and converts to no other, so uint is tried
            // before long; a parsed node converts to either.
            if (value.TryGetValue<uint>(out uint unsigned))
                return unsigned;
            if (value.TryGetValue<long>(out long number))
                return number is >= 0 and <= uint.MaxValue ? (uint)number : null;
            if (value.TryGetValue<string>(out string text)
                && uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint parsed))
                return parsed;
            return null;
        }
    }
}