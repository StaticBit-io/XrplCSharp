#nullable enable
using System;
using System.Threading.Tasks;

using Xrpl.Client;

namespace Xrpl.Core;

/// <summary>
/// A request that stands in the table of its <see cref="LedgerRequestManager"/> and is ready to be
/// written. Made by <c>CoreRegister</c> only.
/// </summary>
public sealed class PendingRequest
{
    internal PendingRequest(LedgerRequestManager manager, TaskInfo entry, Guid id, string message, Task<object> promise)
    {
        Manager = manager;
        Entry = entry;
        Id = id;
        Message = message;
        Promise = promise;
    }

    /// <summary>The id that matches the response to the request.</summary>
    public Guid Id { get; }

    /// <summary>The JSON to write.</summary>
    public string Message { get; }

    /// <summary>
    /// Completes with what the library made of the response. Its continuations run asynchronously,
    /// so a caller never resumes on the receive loop.
    /// </summary>
    public Task<object> Promise { get; }

    /// <summary>
    /// The session the request was prepared for: only that one is written on and can answer. Null without one.
    /// </summary>
    public long? SessionId => Entry.SessionId;

    // The manager and the very entry, because another request can stand under the same id later and
    // a user can replace the manager of a connection.
    internal LedgerRequestManager Manager { get; }

    internal TaskInfo Entry { get; }

    // For tests: completes when a write that did not end at once has ended, and its failure, if it
    // failed, has been dealt with.
    internal Task? Written { get; set; }

    /// <summary>Rejects this very request, and not one that took its id meanwhile.</summary>
    internal void Reject(Exception error) => Manager.RejectOwned(Id, Entry, error);
}
