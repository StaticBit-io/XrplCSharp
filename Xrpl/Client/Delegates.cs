using System.Threading.Tasks;

namespace Xrpl.Client
{
    public delegate Task OnError(string error, string errorMessage, string message, object data);
    public delegate Task OnWarning(string warning, string message);
    public delegate Task OnConnected();
    public delegate Task OnDisconnect(int? code, string? description);
    public delegate Task OnPing(string ping);

    /// <summary>
    /// Why the connection session ended.
    /// </summary>
    public enum SessionEndReason
    {
        /// <summary>
        /// The connection dropped, or the SDK tore it down itself to reconnect after a ping
        /// timeout or a network drop.
        /// </summary>
        ConnectionLost,

        /// <summary>The caller moved to another server with <c>ChangeServer</c>.</summary>
        ServerChanged,

        /// <summary>The caller closed the connection with <c>Disconnect</c>.</summary>
        UserDisconnected,
    }

    /// <summary>
    /// A connection session has ended. Everything the node held against that connection - the
    /// subscriptions above all - went with it.
    /// </summary>
    /// <param name="reason">What ended the session.</param>
    /// <param name="description">Human-readable detail, for logs.</param>
    public delegate Task OnSessionEnded(SessionEndReason reason, string description);
}
