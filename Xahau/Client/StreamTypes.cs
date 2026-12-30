using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Xahau.Client;

/// <summary>The values of <c>type</c> in the messages that a node sends for a subscription.</summary>
internal static class StreamTypes
{
    internal const string LedgerClosed = "ledgerClosed";
    internal const string Transaction = "transaction";
    internal const string ServerStatus = "serverStatus";
    internal const string ValidationReceived = "validationReceived";
    internal const string ManifestReceived = "manifestReceived";
    internal const string ConsensusPhase = "consensusPhase";
    internal const string PeerStatusChange = "peerStatusChange";
    internal const string BookChanges = "bookChanges";
    internal const string PathFind = "path_find";

    internal static IReadOnlyList<string> All { get; } =
    [
        LedgerClosed, Transaction, ServerStatus, ValidationReceived, ManifestReceived, ConsensusPhase, PeerStatusChange,
        BookChanges, PathFind,
    ];

    /// <summary>The one of these that a message has; null for any other.</summary>
    internal static string? Of(JsonElement message) =>
        message.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
            ? All.FirstOrDefault(known => type.ValueEquals(known))
            : null;
}
