using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Xrpl.Tests
{
    /// <summary>Loopback ports for the tests, each handed out once in a process. Compiled into Xahau.Tests as well.</summary>
    internal static class LoopbackPorts
    {
        /// <summary>
        /// Ports this process has already handed out. The OS is free to return a just-released
        /// port to the next caller, and test classes run in parallel (see test.runsettings), so
        /// two callers could otherwise receive the same port and the second server would fail to
        /// bind — silently, because the mock listens on a background thread, leaving the test to
        /// time out instead of reporting a conflict.
        /// </summary>
        private static readonly ConcurrentDictionary<int, byte> ClaimedPorts = new();

        /// <summary>
        /// A loopback port free at the moment of the call and not handed out before.
        /// </summary>
        /// <remarks>
        /// The listener is stopped before returning, so the port is closed when the caller gets
        /// it — several tests need exactly that (connect to a server that is not up yet, start it
        /// later). The gap that leaves cannot be closed while callers need a closed port; what
        /// this does remove is the collision between concurrent callers inside this process,
        /// which is the reachable half of the race.
        /// </remarks>
        public static int GetFreePort()
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();

                if (ClaimedPorts.TryAdd(port, 0))
                {
                    return port;
                }
            }

            throw new InvalidOperationException(
                "GetFreePort: could not obtain an unclaimed loopback port after 50 attempts");
        }

        /// <summary>
        /// A started loopback listener on a port that <see cref="GetFreePort"/> has not handed out and will not hand out later.
        /// </summary>
        /// <remarks>
        /// A test that wants a dead port has a client that keeps knocking on it. The OS does not know that and can give the
        /// same port to a server of a parallel test, which then gets a client that is not its own.
        /// </remarks>
        public static TcpListener StartListener()
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                if (ClaimedPorts.TryAdd(((IPEndPoint)listener.LocalEndpoint).Port, 0))
                {
                    return listener;
                }

                listener.Stop();
            }

            throw new InvalidOperationException(
                "StartListener: could not obtain an unclaimed loopback port after 50 attempts");
        }
    }
}
