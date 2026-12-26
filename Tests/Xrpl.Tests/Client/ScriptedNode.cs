#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Xrpl.Tests
{
    /// <summary>
    /// Items in the order they were added, and a bounded wait for one of them. A test waits for what
    /// happened instead of for time to pass.
    /// </summary>
    internal sealed class Observed<T>
    {
        /// <summary>Long enough for a loaded CI runner; no wait of a passing test comes near it.</summary>
        public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        private readonly object _gate = new object();
        private readonly List<T> _items = new List<T>();
        private TaskCompletionSource _changed = NewSignal();

        public IReadOnlyList<T> Items
        {
            get
            {
                lock (_gate)
                {
                    return _items.ToArray();
                }
            }
        }

        public void Add(T item)
        {
            TaskCompletionSource changed;
            lock (_gate)
            {
                _items.Add(item);
                changed = _changed;
                _changed = NewSignal();
            }

            changed.TrySetResult();
        }

        /// <summary>
        /// Returns the <paramref name="occurrence"/>-th item that matches, counted from one and from the
        /// item at <paramref name="from"/> on.
        /// </summary>
        public async Task<T> WaitAsync(Func<T, bool> matches, int occurrence = 1, int from = 0)
        {
            using CancellationTokenSource limit = new CancellationTokenSource(Limit);
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    T[] found = _items.Skip(from).Where(matches).Take(occurrence).ToArray();
                    if (found.Length == occurrence)
                    {
                        return found[occurrence - 1];
                    }

                    changed = _changed.Task;
                }

                try
                {
                    await changed.WaitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw new System.TimeoutException($"Did not happen within {Limit.TotalSeconds} s. Seen: {string.Join(", ", Items)}");
                }
            }
        }

        private static TaskCompletionSource NewSignal() =>
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>One request as the node received it.</summary>
    internal sealed record NodeRequest(string Id, string Command, string Text)
    {
        public override string ToString() => Command;
    }

    /// <summary>One connection of a client to a <see cref="ScriptedNode"/>.</summary>
    internal sealed class NodeSession
    {
        private readonly Func<byte[], Task> _write;
        private readonly SemaphoreSlim _writing = new SemaphoreSlim(1, 1);
        private readonly NetworkStream _stream;

        public NodeSession(int index, NetworkStream stream, Func<byte[], Task> write)
        {
            Index = index;
            _stream = stream;
            _write = write;
        }

        /// <summary>Counted from zero in the order of the handshakes.</summary>
        public int Index { get; }

        /// <summary>Everything the client sent, in the order of arrival.</summary>
        public Observed<NodeRequest> Requests { get; } = new Observed<NodeRequest>();

        /// <summary>
        /// The same as text, recorded before it is parsed: a message that is no request is in here and not in
        /// <see cref="Requests"/>.
        /// </summary>
        public Observed<string> Texts { get; } = new Observed<string>();

        /// <summary>The client has closed the connection, or it broke.</summary>
        public TaskCompletionSource Left { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Commands => string.Join(",", Requests.Items);

        public Task<NodeRequest> ReceivedAsync(string command, int occurrence = 1) =>
            Requests.WaitAsync(request => request.Command == command, occurrence);

        public Task AnswerAsync(NodeRequest request, string result = "{}") => AnswerAsync(request.Id, result);

        public Task AnswerAsync(string id, string result = "{}") =>
            SendAsync($"{{\"id\":\"{id}\",\"status\":\"success\",\"type\":\"response\",\"result\":{result}}}");

        public Task FailAsync(NodeRequest request, string error) =>
            SendAsync($"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"{error}\"}}");

        public async Task SendAsync(string text)
        {
            await _writing.WaitAsync().ConfigureAwait(false);
            try
            {
                await _write(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        /// <summary>Sends a close frame with <paramref name="code"/> and a <paramref name="reason"/> of at most 123 bytes.</summary>
        public async Task CloseAsync(int code, string reason = "")
        {
            byte[] text = Encoding.UTF8.GetBytes(reason);
            await _writing.WaitAsync().ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync((byte[])[0x88, (byte)(2 + text.Length), (byte)(code >> 8), (byte)code, .. text]).ConfigureAwait(false);
                await _stream.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        /// <summary>Ends the TCP connection without a close frame.</summary>
        public void Drop() => _stream.Socket.Close(0);
    }

    /// <summary>
    /// A node that serves any number of clients at once, records what each connection sent, and
    /// answers only what its script answers: the test decides what comes when.
    /// </summary>
    internal sealed class ScriptedNode : WebSocketTestServerBase
    {
        private readonly Func<NodeSession, NodeRequest, Task> _script;
        private int _handshakes = -1;
        private int _sessions = -1;

        /// <param name="script">What to do with a request. Without one the node is silent.</param>
        public ScriptedNode(Func<NodeSession, NodeRequest, Task>? script = null)
        {
            _script = script ?? ((_, _) => Task.CompletedTask);
            StartAccepting();
        }

        public Observed<NodeSession> Sessions { get; } = new Observed<NodeSession>();

        /// <summary>Awaited before the handshake of each connection is answered; it gets its number.</summary>
        public Func<int, Task>? Handshake { get; set; }

        /// <summary>The node reads nothing until this completes.</summary>
        public Task Reading { get; set; } = Task.CompletedTask;

        /// <summary>
        /// Awaited after the client has said goodbye and before the node lets the connection go. Until
        /// then it can still send.
        /// </summary>
        public Task LettingGo { get; set; } = Task.CompletedTask;

        protected override bool ServesManyClients => true;

        protected override bool ServesClientsTogether => true;

        public Task<NodeSession> SessionAsync(int index) => Sessions.WaitAsync(session => session.Index == index);

        protected override Task BeforeHandshakeAsync()
        {
            int number = Interlocked.Increment(ref _handshakes);
            return Handshake?.Invoke(number).WaitAsync(Token) ?? Task.CompletedTask;
        }

        protected override async Task ServeAsync(NetworkStream stream)
        {
            NodeSession session = new NodeSession(
                Interlocked.Increment(ref _sessions),
                stream,
                payload => WriteFragmentedMessageAsync(stream, payload, fragments: 1));
            Sessions.Add(session);

            try
            {
                while (true)
                {
                    await Reading.WaitAsync(Token).ConfigureAwait(false);
                    string? text = await ReadTextFrameAsync(stream).ConfigureAwait(false);
                    if (text is null)
                    {
                        break;
                    }

                    session.Texts.Add(text);
                    using JsonDocument document = JsonDocument.Parse(text);
                    JsonElement root = document.RootElement;
                    NodeRequest request = new NodeRequest(
                        root.GetProperty("id").ToString(),
                        root.GetProperty("command").GetString() ?? string.Empty,
                        text);
                    session.Requests.Add(request);
                    await _script(session, request).ConfigureAwait(false);
                }
            }
            finally
            {
                session.Left.TrySetResult();
            }

            await LettingGo.WaitAsync(Token).ConfigureAwait(false);
        }
    }
}
