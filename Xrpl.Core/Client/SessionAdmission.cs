#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client.Exceptions;

namespace Xrpl.Core;

/// <summary>
/// The verdict of <c>LedgerConnection.CoreAdmitSessionAsync</c> about a session.
/// </summary>
/// <remarks>
/// <c>default(SessionAdmission)</c> is a <see cref="Retry"/>: a step that decided nothing opens nothing.
/// </remarks>
public readonly struct SessionAdmission
{
    internal enum Verdict
    {
        Retry,
        Accepted,
        Rejected,
    }

    private SessionAdmission(Verdict kind, string? reason, SessionRejectedException? error)
    {
        Kind = kind;
        Reason = reason;
        Error = error;
    }

    internal Verdict Kind { get; }

    internal string? Reason { get; }

    internal SessionRejectedException? Error { get; }

    /// <summary>The session may be used.</summary>
    public static SessionAdmission Accepted => new SessionAdmission(Verdict.Accepted, reason: null, error: null);

    /// <summary>
    /// This attempt failed. The client reconnects, and the attempt counts like one that found no server.
    /// </summary>
    /// <param name="reason">Goes into the text of the status event.</param>
    public static SessionAdmission Retry(string reason) => new SessionAdmission(Verdict.Retry, reason, error: null);

    /// <summary>
    /// The node is the wrong one. The client stops, and every caller gets <paramref name="error"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is null.</exception>
    public static SessionAdmission Rejected(SessionRejectedException error) =>
        new SessionAdmission(Verdict.Rejected, reason: null, error ?? throw new ArgumentNullException(nameof(error)));
}

/// <summary>
/// Sends requests on one session and no other. Works until that session ends, also after it was
/// admitted.
/// </summary>
public interface ISessionRequests
{
    /// <summary>The id of the session, as <c>LedgerConnection.CoreSendAsync</c> takes it.</summary>
    long SessionId { get; }

    /// <summary>
    /// Sends a command and returns its result, an object.
    /// </summary>
    /// <remarks>
    /// <c>admin_user</c> and <c>admin_password</c> are never sent this way: before the admission the
    /// node is not known to be the right one.
    /// </remarks>
    /// <param name="command">The name of the command.</param>
    /// <param name="parameters">Its other fields, copied into the request; may be null.</param>
    /// <param name="cancellationToken">Gives the request up.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="parameters"/> holds admin credentials, <c>id</c> or <c>command</c>.
    /// </exception>
    /// <exception cref="DisconnectedException">The session has ended.</exception>
    Task<JsonElement> SendAsync(string command, JsonObject? parameters, CancellationToken cancellationToken);
}
