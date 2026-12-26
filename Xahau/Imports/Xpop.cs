using System;
using System.Text.Json.Nodes;

namespace Xahau.Imports;

/// <summary>
/// A proof (XPOP) that a transaction is in a validated ledger of the XRP Ledger, as <see cref="XpopReader"/> read it.
/// <b>Nothing in it is verified:</b> anybody can write such a text, and only the node checks the signatures and hashes.
/// </summary>
public sealed class Xpop
{
    private readonly JsonObject _transaction;
    private readonly JsonObject _metadata;

    internal Xpop(
        string blob, string innerBlob, string metadataBlob, JsonObject transaction, JsonObject metadata, string result,
        DateTimeOffset validFrom, DateTimeOffset expires, uint listSequence, string publisherKey)
    {
        Blob = blob;
        InnerBlob = innerBlob;
        MetadataBlob = metadataBlob;
        _transaction = transaction;
        _metadata = metadata;
        InnerResult = result;
        ValidFrom = validFrom;
        Expires = expires;
        ListSequence = listSequence;
        PublisherKey = publisherKey;
    }

    /// <summary>The proof as bytes in hex, which is what the <c>Blob</c> of an <c>Import</c> takes.</summary>
    public string Blob { get; }

    /// <summary>
    /// The transaction of the XRP Ledger, read with the definitions of the XRP Ledger. A new copy at every call.
    /// </summary>
    public JsonObject InnerTransaction => _transaction.DeepClone().AsObject();

    /// <summary>The metadata of that transaction, read with the definitions of the XRP Ledger. A new copy at every call.</summary>
    public JsonObject InnerMetadata => _metadata.DeepClone().AsObject();

    /// <summary>The result of the transaction on the XRP Ledger, such as <c>tesSUCCESS</c>.</summary>
    public string InnerResult { get; }

    /// <summary>
    /// When the list of validators in the proof becomes valid, as the publisher wrote it; 2000-01-01T00:00:00Z when the list
    /// has no such time.
    /// </summary>
    public DateTimeOffset ValidFrom { get; }

    /// <summary>
    /// When the list of validators in the proof expires. From then on the node refuses the proof, by the close time of its last
    /// ledger (<c>Import.cpp:917-939</c>). The ledger that the proof shows has no age limit of its own.
    /// </summary>
    public DateTimeOffset Expires { get; }

    /// <summary>
    /// The number of the validator list. The ledger keeps the highest one of each publisher and refuses a lower one with
    /// <c>tefPAST_IMPORT_VL_SEQ</c>.
    /// </summary>
    public uint ListSequence { get; }

    /// <summary>The master key of the publisher of the list, in hex. The node has to know it.</summary>
    public string PublisherKey { get; }

    internal string InnerBlob { get; }

    internal string MetadataBlob { get; }
}
