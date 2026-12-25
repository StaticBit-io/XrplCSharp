#nullable enable
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Core;

namespace Xrpl.Client;

/// <summary>
/// The node one session leads to, and what is known about it. It is asked when somebody needs to know, on that very
/// session, and once.
/// </summary>
internal sealed class SessionNode
{
    private readonly ISessionRequests _requests;
    private readonly object _gate = new object();
    private NodeIdentity? _known;
    private Task<NodeIdentity>? _question;
    private bool _silent;
    private bool _usedByConnect;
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

    /// <summary>
    /// Returns what the node is, and asks it if that is not known. Several callers share one question. An error is not
    /// kept, so the next caller asks again; a node that did not answer in time is not asked twice, because every
    /// transaction would wait for it.
    /// </summary>
    /// <param name="apiVersion">Sent with the question, as with every request; null for none.</param>
    public Task<NodeIdentity> ReadAsync(uint? apiVersion)
    {
        lock (_gate)
        {
            if (_known is NodeIdentity known)
                return Task.FromResult(known);
            if (_silent)
                return Task.FromResult(default(NodeIdentity));

            return AskLocked(apiVersion);
        }
    }

    /// <summary>
    /// The question <c>Connect()</c> has always asked. The first call on a session uses an answer that is already there;
    /// a later one asks again, because it also shows that the node still answers.
    /// </summary>
    /// <param name="apiVersion">See <see cref="ReadAsync"/>.</param>
    public Task<NodeIdentity> ReadForConnectAsync(uint? apiVersion)
    {
        lock (_gate)
        {
            bool again = _usedByConnect;
            _usedByConnect = true;
            return !again && _known is NodeIdentity known ? Task.FromResult(known) : AskLocked(apiVersion);
        }
    }

    /// <summary>
    /// Keeps what an answer says. Nothing takes back that a node belongs to another network.
    /// </summary>
    public void Learn(NodeIdentity identity)
    {
        lock (_gate)
        {
            if (_known is not { IsForeign: true })
                _known = identity;
        }
    }

    /// <summary>True for the first caller.</summary>
    public bool TryTakeWarning() => Interlocked.Exchange(ref _warned, 1) == 0;

    private Task<NodeIdentity> AskLocked(uint? apiVersion)
    {
        if (_question is not { IsCompleted: false })
        {
            _question = AskAsync(apiVersion);

            // Every caller may have given up by the time it fails.
            _ = _question.ContinueWith(
                failed => failed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return _question;
    }

    private async Task<NodeIdentity> AskAsync(uint? apiVersion)
    {
        JsonObject? parameters = apiVersion is uint version ? new JsonObject { ["api_version"] = version } : null;
        try
        {
            JsonElement answer = await _requests.SendAsync("server_info", parameters, CancellationToken.None).ConfigureAwait(false);
            Learn(NodeIdentity.Read(answer));
            return Known ?? default;
        }
        catch (Exceptions.TimeoutException)
        {
            lock (_gate)
            {
                _silent = true;
            }

            throw;
        }
    }
}
