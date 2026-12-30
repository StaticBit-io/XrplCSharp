namespace Xahau.Models.Transactions;

/// <summary>Puts the manifest of a validator on the ledger.</summary>
/// <remarks>
/// The transaction has no signature and uses no sequence number: the signatures inside the manifest are its authority.
/// Anyone may pass it on; the account is the one of the master key and pays the fee.
/// </remarks>
public sealed class SetManifestResponse : XahauTransactionResponse
{
    /// <summary>The manifest, which names the validator's keys and is signed by them.</summary>
    public Manifest? Manifest { get; init; }
}

/// <summary>A validator's statement of which key signs for its master key (<c>Manifest.cpp</c>).</summary>
public sealed class Manifest
{
    /// <summary>
    /// The version of the form; absent means 0, the only one. A node takes no new manifest that has the field, not even with 0.
    /// </summary>
    public ushort? Version { get; init; }

    /// <summary>
    /// The number of the manifest, higher than that of the one it replaces. 4294967295 revokes the master key.
    /// </summary>
    public uint? Sequence { get; init; }

    /// <summary>The master key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The key that signs for the master key, in hex; a revocation has none.</summary>
    public string? SigningPubKey { get; init; }

    /// <summary>The signature of that key over the manifest, in hex; a revocation has none.</summary>
    public string? Signature { get; init; }

    /// <summary>The signature of the master key over the manifest, in hex.</summary>
    public string? MasterSignature { get; init; }

    /// <summary>The domain of the validator, as bytes in hex.</summary>
    public string? Domain { get; init; }
}
