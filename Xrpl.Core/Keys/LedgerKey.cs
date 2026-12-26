#nullable enable

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;

using Xrpl.AddressCodec;
using Xrpl.Keypairs;
using Xrpl.Wallet;

namespace Xrpl.Core
{
    /// <summary>
    /// A key that signs and never shows its secret: there is no member that returns the private key
    /// or the seed, and none of them appears in <see cref="ToString"/>, in JSON, in the debugger or
    /// in an exception message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It does not say which account it controls. <see cref="DerivedAddress"/> is the address that
    /// belongs to the public key; as a regular key or a signer the same key acts for other accounts,
    /// and for different ones on different networks. The wallet class of the network knows the account.
    /// </para>
    /// <para>
    /// <b>What <see cref="Dispose"/> erases.</b> The private key of this object: 33 bytes in a pinned
    /// array, which the garbage collector never moves and so never leaves a copy of behind. The
    /// arrays this class decodes a seed, secret numbers or a private key into are cleared before the
    /// factory returns. No factory writes the private key to a string.
    /// </para>
    /// <para>
    /// <b>What cannot be erased.</b> The arguments of the factories: a seed, a mnemonic, secret
    /// numbers, a text or a private key given as a <see cref="string"/> stays in memory until the
    /// garbage collector reuses it, and entropy given as an array belongs to the caller, who can
    /// clear it. An Ed25519 signature leaves the SHA-512 of the key and its nonce, either of which is
    /// enough to forge signatures, in arrays the Ed25519 library does not clear; for
    /// secp256k1 the scalar and the nonce are cleared. The short-lived arrays of the factories and of <see cref="Sign"/> are not
    /// pinned: the garbage collector may have copied one before it was cleared. Out of reach are also
    /// the temporary strings and buffers inside the decoders and key derivation functions, the state of
    /// the hash functions, the BIP-32 nodes between a mnemonic and its key, and pages the operating
    /// system has written to disk. A key that is not disposed is not erased:
    /// there is no finalizer.
    /// </para>
    /// <para>
    /// <b>Threads.</b> All members can be used from several threads. A key held here makes one
    /// signature at a time. <see cref="Dispose"/> waits for the one in progress, which completes;
    /// every later <see cref="Sign"/> throws <see cref="ObjectDisposedException"/>, so no signature is
    /// ever made with an erased or half-erased key. An external signer is called without a lock: it
    /// has to allow calls from several threads itself, and <see cref="Dispose"/> does not wait for it.
    /// </para>
    /// </remarks>
    public sealed class LedgerKey : IDisposable
    {
        private const int KeyLength = 33;
        private const int Ed25519SignatureLength = 64;
        private const byte Ed25519Prefix = 0xED;
        private const int Rfc1751WordCount = 12;

        private readonly Lock _gate = new Lock();

        // Both are hidden from the debugger: the target of the delegate may hold a secret as well.
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly byte[]? _privateKey;

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private Func<byte[], byte[]>? _externalSign;

        private bool _disposed;

        private LedgerKey(string publicKey)
        {
            byte[] keyBytes = DecodePublicKey(publicKey);
            PublicKey = publicKey;
            DerivedAddress = XrplKeypairs.DeriveAddressFromBytes(keyBytes);
            Algorithm = keyBytes[0] == Ed25519Prefix ? KeyDerivation.Ed25519 : KeyDerivation.Secp256k1;
        }

        private LedgerKey(string publicKey, ReadOnlySpan<byte> privateKey)
            : this(publicKey)
        {
            _privateKey = GC.AllocateUninitializedArray<byte>(privateKey.Length, pinned: true);
            privateKey.CopyTo(_privateKey);
        }

        private LedgerKey(string publicKey, Func<byte[], byte[]> sign)
            : this(publicKey)
        {
            _externalSign = sign;
        }

        /// <summary>The public key, hex: 33 bytes.</summary>
        public string PublicKey { get; }

        /// <summary>
        /// The classic address that belongs to <see cref="PublicKey"/>. Not necessarily the account
        /// this key signs for, see the remarks of the class.
        /// </summary>
        public string DerivedAddress { get; }

        /// <summary>The algorithm of <see cref="PublicKey"/>: <c>ed25519</c> or <c>secp256k1</c>.</summary>
        public string Algorithm { get; }

        /// <summary>The key of a seed.</summary>
        /// <param name="seed">The base58 seed.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>; the one the seed itself names when null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="seed"/> is null.</exception>
        /// <exception cref="EncodingFormatException">The seed is malformed.</exception>
        /// <exception cref="ArgumentException">The algorithm is unknown. <c>XrplWallet</c> takes any unknown name for secp256k1 instead.</exception>
        public static LedgerKey FromSeed(string seed, string? algorithm = null)
        {
            ArgumentNullException.ThrowIfNull(seed);
            XrplCodec.DecodedSeed decoded = XrplCodec.DecodeSeed(seed);
            return FromOwnEntropy(decoded.Bytes, algorithm ?? decoded.Type);
        }

        /// <summary>The key of a private key; the public key is derived from it.</summary>
        /// <param name="privateKey">
        /// The private key, hex: <c>ED</c> and 32 bytes for Ed25519, otherwise a secp256k1 scalar, with
        /// the prefix <c>00</c> or without it.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="privateKey"/> is null.</exception>
        /// <exception cref="FormatException">The key is not hex.</exception>
        /// <exception cref="ArgumentException">The key is not a valid secp256k1 scalar.</exception>
        public static LedgerKey FromPrivateKey(string privateKey)
        {
            byte[] keyBytes = DecodePrivateKey(privateKey);
            try
            {
                return new LedgerKey(XrplKeypairs.DerivePublicKey(keyBytes).ToHex(), keyBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }

        /// <summary>The key of a pair. The public key is derived from the private one and has to be the one given.</summary>
        /// <remarks>
        /// With two keys in the wrong order the private one would become <see cref="PublicKey"/>, which everybody may see. For
        /// Ed25519 only this comparison finds that: both begin with <c>ED</c>.
        /// </remarks>
        /// <param name="publicKey">The public key, hex: 33 bytes.</param>
        /// <param name="privateKey">The private key, hex, as <see cref="FromPrivateKey"/> takes it.</param>
        /// <exception cref="ArgumentNullException">A key is null.</exception>
        /// <exception cref="FormatException">A key is not hex.</exception>
        /// <exception cref="ArgumentException">
        /// The public key does not have the form of one, the private key could never sign, or the two do not belong together.
        /// </exception>
        public static LedgerKey FromKeyPair(string publicKey, string privateKey) =>
            FromKeyPair(publicKey, privateKey, mustMatch: true);

        /// <summary>
        /// <see cref="FromKeyPair(string, string)"/> without the comparison, for <c>XrplWallet</c>: its public fields can be set
        /// to a pair that does not match. For the client libraries; an application has no use for it.
        /// </summary>
        /// <param name="publicKey">The public key, hex: 33 bytes. Anybody can read it from the result.</param>
        /// <param name="privateKey">The private key, hex.</param>
        /// <exception cref="ArgumentNullException">A key is null.</exception>
        /// <exception cref="FormatException">A key is not hex.</exception>
        /// <exception cref="ArgumentException">The public key does not have the form of one, or the private key could never sign.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static LedgerKey FromUncheckedKeyPair(string publicKey, string privateKey) =>
            FromKeyPair(publicKey, privateKey, mustMatch: false);

        private static LedgerKey FromKeyPair(string publicKey, string privateKey, bool mustMatch)
        {
            ArgumentNullException.ThrowIfNull(publicKey);
            byte[] keyBytes = DecodePrivateKey(privateKey);
            try
            {
                // Also for its check of the scalar: better refused here than at the first signature.
                byte[] derived = XrplKeypairs.DerivePublicKey(keyBytes);
                if (mustMatch && !DecodePublicKey(publicKey).AsSpan().SequenceEqual(derived))
                    throw new ArgumentException("The two keys do not belong together.", nameof(publicKey));
                return new LedgerKey(publicKey, keyBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }

        /// <summary>The key of the seed that 16 bytes of entropy make.</summary>
        /// <param name="entropy">The 16 bytes. Not kept and not changed; the caller can clear them afterwards.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>; <c>ed25519</c> when null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entropy"/> is null. No random key is made here.</exception>
        /// <exception cref="ArgumentException">The entropy is not 16 bytes, or the algorithm is unknown.</exception>
        public static LedgerKey FromEntropy(byte[] entropy, string? algorithm = null)
        {
            ArgumentNullException.ThrowIfNull(entropy);
            (byte[] privateKey, byte[] publicKey) = XrplKeypairs.DeriveKeyBytes(entropy, algorithm ?? KeyDerivation.Ed25519);
            try
            {
                return new LedgerKey(publicKey.ToHex(), privateKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        /// <summary>The key of a mnemonic, BIP-39 or RFC 1751.</summary>
        /// <param name="mnemonic">The words, separated by spaces; with RFC 1751 twelve, separated by any whitespace.</param>
        /// <param name="derivationPath">The BIP-32 path; <c>m/44'/144'/0'/0/0</c> when null. Not used with RFC 1751.</param>
        /// <param name="encoding"><c>rfc1751</c>, or anything else for BIP-39.</param>
        /// <param name="algorithm">
        /// With RFC 1751 <c>ed25519</c> or <c>secp256k1</c>, the latter when null. Not used with BIP-39,
        /// whose keys are always secp256k1.
        /// </param>
        /// <param name="passphrase">The BIP-39 passphrase. Not used with RFC 1751.</param>
        /// <exception cref="ArgumentNullException"><paramref name="mnemonic"/> is null.</exception>
        /// <exception cref="Xrpl.Client.Exceptions.ValidationException">The words are not a BIP-39 mnemonic.</exception>
        /// <exception cref="FormatException">The derivation path is malformed.</exception>
        /// <exception cref="ArgumentException">
        /// An RFC 1751 phrase does not have twelve words, has an unknown word or fails its parity check,
        /// or the algorithm is unknown.
        /// </exception>
        public static LedgerKey FromMnemonic(
            string mnemonic,
            string? derivationPath = null,
            string? encoding = null,
            string? algorithm = null,
            string? passphrase = null)
        {
            ArgumentNullException.ThrowIfNull(mnemonic);
            if (KeyDerivation.IsRfc1751(encoding))
            {
                return FromOwnEntropy(DecodeRfc1751(mnemonic), algorithm ?? KeyDerivation.Secp256k1);
            }

            (byte[] privateKey, string publicKey) = KeyDerivation.DeriveBip39(mnemonic, derivationPath, passphrase);
            try
            {
                return new LedgerKey(publicKey, privateKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        /// <summary>The key of eight secret numbers.</summary>
        /// <param name="numbers">Eight groups of six digits.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <exception cref="ArgumentException">The numbers are malformed, a checksum does not match, or the algorithm is unknown.</exception>
        public static LedgerKey FromSecretNumbers(string[] numbers, string algorithm = "secp256k1") =>
            FromOwnEntropy(XummExtension.EntropyFromXummNumbers(numbers), algorithm);

        /// <summary>The key of secret numbers in one string.</summary>
        /// <param name="secret">Eight groups of six digits, separated by whitespace.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>.</param>
        /// <exception cref="ArgumentException">The numbers are malformed, a checksum does not match, or the algorithm is unknown.</exception>
        public static LedgerKey FromSecretString(string secret, string algorithm = "secp256k1") =>
            FromSecretNumbers(XummExtension.ParseSecretString(secret), algorithm);

        /// <summary>The key of any text, after its whitespace has been normalized.</summary>
        /// <param name="text">The text.</param>
        /// <param name="salt">A salt, trimmed; none when null or blank.</param>
        /// <param name="caseInsensitive">Whether the text is put into lower case first.</param>
        /// <param name="algorithm"><c>ed25519</c> or <c>secp256k1</c>; <c>ed25519</c> when null.</param>
        /// <param name="kdf">How the text becomes entropy.</param>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
        /// <exception cref="ArgumentException">The algorithm or the <paramref name="kdf"/> is unknown.</exception>
        public static LedgerKey FromNormalizedText(
            string text,
            string? salt = null,
            bool caseInsensitive = true,
            string? algorithm = null,
            TextWalletKdf kdf = TextWalletKdf.Sha256)
        {
            ArgumentNullException.ThrowIfNull(text);
            return FromOwnEntropy(
                KeyDerivation.EntropyFromText(text, salt, caseInsensitive, kdf),
                algorithm ?? KeyDerivation.Ed25519);
        }

        /// <summary>A key whose private part is elsewhere, in a hardware module or another process.</summary>
        /// <param name="publicKey">The public key, hex: 33 bytes.</param>
        /// <param name="sign">
        /// Signs a message. It gets a copy of the bytes given to <see cref="Sign"/>, not a hash of them: for
        /// secp256k1 it signs their SHA-512Half and returns DER with a low S, for Ed25519 it signs the
        /// bytes themselves and returns 64 bytes. The result is not checked.
        /// </param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="FormatException">The public key is not hex.</exception>
        /// <exception cref="ArgumentException">The public key does not have the form of one.</exception>
        public static LedgerKey FromExternalSigner(string publicKey, Func<byte[], byte[]> sign)
        {
            ArgumentNullException.ThrowIfNull(publicKey);
            ArgumentNullException.ThrowIfNull(sign);
            return new LedgerKey(publicKey, sign);
        }

        /// <summary>Signs a message.</summary>
        /// <param name="message">The bytes to sign; for secp256k1 their SHA-512Half is signed.</param>
        /// <returns>The signature: 64 bytes for Ed25519, DER for secp256k1.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The external signer returned null.</exception>
        public byte[] Sign(byte[] message)
        {
            ArgumentNullException.ThrowIfNull(message);

            Func<byte[], byte[]> externalSign;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_privateKey != null)
                {
                    return XrplKeypairs.Sign((ReadOnlySpan<byte>)message, _privateKey);
                }

                externalSign = _externalSign!;
            }

            // Outside the lock: foreign code may take long, or come back to this object from another thread.
            // It gets a copy, so it can neither change the caller's array nor see it change.
            return externalSign((byte[])message.Clone()) ?? throw new InvalidOperationException("The external signer returned no signature.");
        }

        /// <summary>Verifies a signature.</summary>
        /// <remarks>
        /// A secp256k1 signature with a high S verifies as well, although a ledger may refuse it.
        /// <see cref="Sign"/> makes a low S.
        /// </remarks>
        /// <param name="publicKey">The public key, hex: 33 bytes.</param>
        /// <param name="message">The bytes that were signed.</param>
        /// <param name="signature">The signature: 64 bytes for Ed25519, DER for secp256k1. Anything else does not verify.</param>
        /// <returns>Whether the signature was made for this message with the private key of <paramref name="publicKey"/>.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="FormatException">The public key is not hex.</exception>
        /// <exception cref="ArgumentException">
        /// The public key does not have the form of one, or is a secp256k1 key that is not a point of the
        /// curve. With such an Ed25519 key the result is false.
        /// </exception>
        public static bool Verify(string publicKey, byte[] message, byte[] signature)
        {
            ArgumentNullException.ThrowIfNull(publicKey);
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(signature);

            byte[] keyBytes = DecodePublicKey(publicKey);
            if (keyBytes[0] == Ed25519Prefix && signature.Length != Ed25519SignatureLength)
            {
                // The Ed25519 library throws for another length.
                return false;
            }

            return XrplKeypairs.Verify(message, signature.ToHex(), keyBytes.ToHex());
        }

        /// <summary>
        /// Erases the private key, or lets go of the external signer. The public key and the address
        /// stay readable. What is erased and what cannot be is in the remarks of the class.
        /// </summary>
        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                CryptographicOperations.ZeroMemory(_privateKey);
                _externalSign = null;
            }
        }

        /// <summary>The derived address; never a secret.</summary>
        public override string ToString() => $"{nameof(LedgerKey)} {DerivedAddress}";

        /// <summary>The key array, so tests can see that it is pinned and that <see cref="Dispose"/> cleared it.</summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        internal byte[]? KeyArray => _privateKey;

        // For entropy that was decoded here, so nobody else will clear it.
        private static LedgerKey FromOwnEntropy(byte[] entropy, string algorithm)
        {
            try
            {
                // FromEntropy would silently take null for its own default.
                ArgumentNullException.ThrowIfNull(algorithm);
                return FromEntropy(entropy, algorithm);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(entropy);
            }
        }

        // The decoder itself takes some phrases with a word missing and gives another key for them. The
        // published wallet has to keep that; here such a phrase is refused.
        private static byte[] DecodeRfc1751(string mnemonic)
        {
            string[] words = mnemonic.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != Rfc1751WordCount)
            {
                throw new ArgumentException($"An RFC 1751 phrase has {Rfc1751WordCount} words, not {words.Length}.", nameof(mnemonic));
            }

            try
            {
                return RFC1751.RFC1751MnemonicToKey(string.Join(' ', words));
            }
            catch (Exception e) when (e.GetType() == typeof(Exception))
            {
                // The decoder reports a parity error with the base class; its message names positions, not words.
                throw new ArgumentException(e.Message, nameof(mnemonic), e);
            }
        }

        private static byte[] DecodePublicKey(string publicKey)
        {
            byte[] keyBytes = publicKey.FromHex();
            // Any bytes hash to an address, and funds sent to the address of a malformed key are lost.
            if (keyBytes.Length != KeyLength || keyBytes[0] is not (Ed25519Prefix or 0x02 or 0x03))
            {
                throw new ArgumentException("The public key must be 33 bytes that start with ED, 02 or 03.", nameof(publicKey));
            }

            return keyBytes;
        }

        /// <summary>
        /// The 33-byte XRPL form of a private key given as hex, with the forms and the algorithm the
        /// string overload of <see cref="XrplKeypairs.Sign(byte[], string)"/> reads in it.
        /// </summary>
        private static byte[] DecodePrivateKey(string privateKey)
        {
            ArgumentNullException.ThrowIfNull(privateKey);
            byte[] given = privateKey.FromHex();
            try
            {
                byte[] keyBytes = new byte[KeyLength];
                if (given.Length == KeyLength && given[0] == Ed25519Prefix)
                {
                    given.CopyTo(keyBytes, 0);
                    return keyBytes;
                }

                // A secp256k1 key is a number: leading zeros do not count.
                ReadOnlySpan<byte> scalar = given;
                while (scalar.Length > KeyLength - 1)
                {
                    if (scalar[0] != 0)
                    {
                        throw new ArgumentException("The private key must be 33 bytes that start with ED or 00, or the 32 bytes of a secp256k1 key.", nameof(privateKey));
                    }

                    scalar = scalar[1..];
                }

                scalar.CopyTo(keyBytes.AsSpan(KeyLength - scalar.Length));
                return keyBytes;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(given);
            }
        }
    }
}
