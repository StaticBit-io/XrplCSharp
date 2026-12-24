using System.Net.Sockets;

using Xrpl.Client;

namespace ConnectionSubclass
{
    /// <summary>
    /// Uses types whose names a base class of <see cref="Connection"/> could take for its members.
    /// </summary>
    public class SocketConnection : Connection
    {
        public SocketConnection() : base("ws://localhost:6006")
        {
        }

        public bool SupportsIPv4 => Socket.OSSupportsIPv4;

        public string Names => nameof(Socket.OSSupportsIPv4) + Options.Text + Requests.Count + Waiters.Count;
    }

    public static class Options
    {
        public static string Text => "options";
    }

    public static class Requests
    {
        public static int Count => 1;
    }

    public static class Waiters
    {
        public static int Count => 1;
    }
}
