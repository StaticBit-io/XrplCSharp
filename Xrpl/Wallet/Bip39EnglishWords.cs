using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Security.Cryptography;

using NBitcoin;

namespace Xrpl.Wallet
{
    /// <summary>
    /// The BIP-39 English wordlist with an index by word. NBitcoin searches its lists from the start for every word, and its
    /// <see cref="Mnemonic"/> looks each word up in the lists of all languages, which is too slow to run on every key press.
    /// </summary>
    internal static class Bip39EnglishWords
    {
        private const int BitsPerWord = 11;

        private static readonly Lazy<ReadOnlyCollection<string>> _words =
            new Lazy<ReadOnlyCollection<string>>(() => Wordlist.English.GetWords());

        private static readonly Lazy<Dictionary<string, int>> _indexes = new Lazy<Dictionary<string, int>>(() =>
        {
            ReadOnlyCollection<string> words = _words.Value;
            Dictionary<string, int> indexes = new Dictionary<string, int>(words.Count, StringComparer.Ordinal);
            for (int i = 0; i < words.Count; i++)
                indexes.Add(words[i], i);
            return indexes;
        });

        internal static ReadOnlyCollection<string> Words => _words.Value;

        internal static bool Contains(string word) => _indexes.Value.ContainsKey(word);

        /// <summary>Checks the checksum of a phrase that is written exactly in words of the English list.</summary>
        /// <param name="words">12, 15, 18, 21 or 24 words.</param>
        /// <returns><c>null</c> when an element is not a word of the list as it stands, so the checksum cannot be told here.</returns>
        internal static bool? HasValidChecksum(string[] words)
        {
            // Each word carries 11 bits, and every 33 bits are 32 of entropy and one of the checksum.
            int checksumBits = words.Length / 3;
            int entropyLength = checksumBits * 4;

            Span<byte> bytes = stackalloc byte[33];
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            bytes.Clear();
            try
            {
                int position = 0;
                foreach (string word in words)
                {
                    if (word == null || !_indexes.Value.TryGetValue(word, out int index))
                        return null;

                    for (int bit = BitsPerWord - 1; bit >= 0; bit--, position++)
                    {
                        if ((index >> bit & 1) != 0)
                            bytes[position >> 3] |= (byte)(0x80 >> (position & 7));
                    }
                }

                SHA256.HashData(bytes[..entropyLength], hash);
                int unused = 8 - checksumBits;
                return bytes[entropyLength] >> unused == hash[0] >> unused;
            }
            finally
            {
                // The entropy is the secret of the wallet.
                CryptographicOperations.ZeroMemory(bytes);
                CryptographicOperations.ZeroMemory(hash);
            }
        }
    }
}
