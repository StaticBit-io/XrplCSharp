#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Core;

namespace Xrpl.Client;

/// <summary>
/// The node one session leads to, and what is known about it. It is asked at most once, on that very session, when a
/// transaction needs to know and no other answer has told yet.
/// </summary>
internal sealed class SessionNode
{
    /// <summary>
    /// How long the question may take. After that the node is one that does not say what it is, and gets the transaction:
    /// a slow answer must not keep anybody from trading.
    /// </summary>
    internal static readonly TimeSpan QuestionLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a transaction may wait for the answer of a node: half of the timeout of its call, up to
    /// <see cref="QuestionLimit"/>, for all the nodes it meets together. A node met after that time was used up
    /// still gets a second, so that a slow node before it does not make it one that was never asked; but never more than half of
    /// what is left of the timeout, because the transaction itself needs the rest.
    /// </summary>
    /// <param name="call">The timeout of the call; one that is not positive means none.</param>
    /// <param name="spent">What earlier questions of the same call have taken.</param>
    internal static TimeSpan TimeForQuestion(TimeSpan call, TimeSpan spent)
    {
        TimeSpan least = TimeSpan.FromSeconds(1);
        if (call <= TimeSpan.Zero)
            return Max(QuestionLimit - spent, least);

        TimeSpan left = Max(call - spent, TimeSpan.Zero);
        return Max(Min(QuestionLimit, call / 2) - spent, Min(least, left / 2));

        static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    }

    private readonly ISessionRequests _requests;
    private readonly object _gate = new object();
    private NodeIdentity? _known;
    private Task? _question;
    private int _warned;

    public SessionNode(ISessionRequests requests)
    {
        _requests = requests;
        SessionId = requests.SessionId;
    }

    public long SessionId { get; }

    /// <summary>What the node has said; null while it has not.</summary>
    public NodeIdentity? Known
    {
        get
        {
            lock (_gate)
            {
                return _known;
            }
        }
    }

    public bool IsForeign => Known is { IsForeign: true };

    /// <summary>Whether there is nothing left to ask: the node has said what it is, or has been asked in vain.</summary>
    public bool IsSettled
    {
        get
        {
            lock (_gate)
            {
                return _known is not null || _question is { IsCompleted: true };
            }
        }
    }

    /// <summary>
    /// Asks the node if there is something to ask. All callers share one question; it does not fail, and
    /// <see cref="Known"/> says what came of it.
    /// </summary>
    /// <param name="apiVersion">Sent with the question, as with every request; null for none.</param>
    public Task AskAsync(uint? apiVersion)
    {
        lock (_gate)
        {
            return _known is not null ? Task.CompletedTask : _question ??= SendQuestionAsync(apiVersion);
        }
    }

    /// <summary>
    /// Keeps what an answer says. That a node belongs to Xahau is final, and an answer that says nothing changes nothing.
    /// </summary>
    public void Learn(NodeIdentity identity)
    {
        lock (_gate)
        {
            if (_known is not { IsForeign: true } && (_known is null || identity != default))
                _known = identity;
        }
    }

    /// <summary>True for the first caller.</summary>
    public bool TryTakeWarning() => Interlocked.Exchange(ref _warned, 1) == 0;

    private async Task SendQuestionAsync(uint? apiVersion)
    {
        JsonObject? parameters = apiVersion is uint version ? new JsonObject { ["api_version"] = version } : null;
        using CancellationTokenSource limit = new CancellationTokenSource(QuestionLimit);
        try
        {
            JsonElement answer = await _requests.SendAsync("server_info", parameters, limit.Token).ConfigureAwait(false);
            Learn(NodeIdentity.Read(answer));
        }
        catch (Exception)
        {
            // An error, no answer in time, or the end of the session: the node has not said what it is.
        }
    }
}
