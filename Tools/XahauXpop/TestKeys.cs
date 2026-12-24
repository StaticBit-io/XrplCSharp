using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Xrpl.Keypairs;

namespace XahauXpopTool;

/// <summary>
/// TEST KEYS, WORTHLESS BY DESIGN. Everybody can derive the private keys from the phrase below, which is public in this
/// repository. A node that trusts them accepts any proof anybody makes up, and with it takes over accounts. They belong
/// into the configuration of the local stand and nowhere else.
/// </summary>
internal static class TestKeys
{
    private const string Phrase = "XrplCSharp Xahau stand, public test key, never trust it: ";

    private const int ValidatorCount = 5;

    /// <summary>The publisher of the validator list. Its master key is the one the stand trusts.</summary>
    internal static ManifestKeys Publisher { get; } = new ManifestKeys("publisher");

    /// <summary>The validators of the invented network.</summary>
    internal static IReadOnlyList<ManifestKeys> Validators { get; } =
        Enumerable.Range(1, ValidatorCount).Select(number => new ManifestKeys($"validator {number}")).ToList();

    internal static IXrplKeyPair Derive(string role, string algorithm)
    {
        byte[] entropy = SHA256.HashData(Encoding.UTF8.GetBytes(Phrase + role))[..16];
        return XrplKeypairs.DeriveKeypair(XrplKeypairs.GenerateSeed(entropy, algorithm));
    }
}

/// <summary>
/// The two keys of a publisher or validator: the master key that names it, and the key it signs with. The node refuses a
/// manifest in which they are the same, and accepts only secp256k1 for signing validations.
/// </summary>
internal sealed class ManifestKeys
{
    internal ManifestKeys(string role)
    {
        Master = TestKeys.Derive($"{role}, master", "ed25519");
        Signing = TestKeys.Derive($"{role}, signing", "secp256k1");
    }

    internal IXrplKeyPair Master { get; }

    internal IXrplKeyPair Signing { get; }
}
