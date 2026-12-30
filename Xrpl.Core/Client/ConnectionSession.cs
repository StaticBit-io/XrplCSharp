using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Xrpl.Client
{
    /// <summary>
    /// Represents an isolated connection session with its own WebSocketClient and state.
    /// Used for per-session isolation during ChangeServer operations.
    /// 
    /// Each session has:
    /// - Unique session ID for callback validation
    /// - Own WebSocketClient instance
    /// - Own intentional disconnect flag (not shared with other sessions)
    /// - Completion TaskCompletionSource that signals when OnDisconnected has run
    /// - Own admission: until it is given, only the admission step may write on the socket
    /// 
    /// This prevents race conditions where old session callbacks affect new session state.
    /// </summary>
    internal class ConnectionSession
    {
        private static long _sessionIdCounter = 0;
        
        public long SessionId { get; }

        /// <summary>
        /// The connection transition this session was created under - see
        /// <c>LedgerConnection.TakeOver</c>.
        /// </summary>
        /// <remarks>
        /// A socket callback carries the session, and the session carries the generation, so a
        /// close or a failure can tell whether the transition that opened this socket is still the
        /// one in charge of the connection. If it is not, a later operation owns the connection now
        /// and the callback confines itself to announcing that the session ended.
        /// </remarks>
        public long Generation { get; }

        public WebSocketClient? Socket { get; private set; }
        public bool IsIntentionalDisconnect { get; set; }
        public bool IsRetiring { get; private set; }
        
        private readonly TaskCompletionSource<bool> _completionTcs;

        private int _endNotified;

        private int _opened;

        private int _ignoredFrames;

        private enum AdmissionState
        {
            Pending,
            Admitted,
            Ended,
        }

        // Written under the transition lock only; it goes one way.
        private volatile AdmissionState _admission = AdmissionState.Pending;

        /// <summary>The timer of the attempt that opens this session.</summary>
        public System.Timers.Timer? AttemptTimer { get; set; }

        private readonly TaskCompletionSource<bool> _settled =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly Func<Action<Exception>> _captureUnbound;

        private Action<Exception>? _rejectUnbound;

        private readonly TaskCompletionSource<bool> _opening =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _ended =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _stepReturned =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly CancellationTokenSource _stepCancellation = new CancellationTokenSource();

        /// <summary>
        /// Whether this session was ever admitted, which it stays after its end.
        /// </summary>
        /// <remarks>
        /// The session object is created before <c>ws.Connect()</c> is even called, so its
        /// existence says nothing about whether a connection happened. A failed attempt still
        /// reaches the close callback and would otherwise be announced as a session that ended -
        /// once per retry - when nothing was ever subscribed to lose.
        /// </remarks>
        public bool IsOpened => Volatile.Read(ref _opened) == 1;

        /// <summary>
        /// How many frames were ignored because the session was not admitted. Counted on the receive loop
        /// and read by the attempt when its time is up.
        /// </summary>
        public int IgnoredFrames => Volatile.Read(ref _ignoredFrames);

        /// <summary>Counts one more.</summary>
        public void CountIgnoredFrame() => Interlocked.Increment(ref _ignoredFrames);

        /// <summary>The session may be used for requests: it was admitted and has not ended.</summary>
        public bool IsAdmitted => _admission == AdmissionState.Admitted;

        /// <summary>The session is over, whether it was admitted or not.</summary>
        public bool IsEnded => _admission == AdmissionState.Ended;

        /// <summary>
        /// Completes when the reconnect loop may look at the session: it was admitted, or it ended
        /// and what had to be announced before the next attempt is announced.
        /// </summary>
        public Task Settled => _settled.Task;

        /// <summary>
        /// Completes when all that follows the opening of the socket is done, the <c>OnConnected</c>
        /// handler and what comes after it included. For tests.
        /// </summary>
        public Task Opening => _opening.Task;

        /// <summary>Records that.</summary>
        public void MarkOpeningDone() => _opening.TrySetResult(true);

        /// <summary>Completes when the session ends.</summary>
        public Task Ended => _ended.Task;

        /// <summary>
        /// The token of the admission step. Cancelled when the session ends and only then, so
        /// it outlives an admission.
        /// </summary>
        public CancellationToken StepToken { get; }

        /// <summary>
        /// Admits the session. Must be called under the transition lock.
        /// </summary>
        /// <returns><c>false</c> when the session is not waiting for its admission any more.</returns>
        public bool TryAdmit()
        {
            if (_admission != AdmissionState.Pending)
            {
                return false;
            }

            _admission = AdmissionState.Admitted;
            Volatile.Write(ref _opened, value: 1);
            _settled.TrySetResult(true);
            return true;
        }

        /// <summary>
        /// Ends the session: nothing is written on it from here on. Must be called under the
        /// transition lock, which is safe: whoever waits for the signals resumes elsewhere.
        /// </summary>
        /// <param name="settle">
        /// <c>false</c> when the caller calls <see cref="Settle"/> itself, after it has announced
        /// what the next attempt must not overtake.
        /// </param>
        /// <returns><c>true</c> for the caller that ended it.</returns>
        public bool End(bool settle = true)
        {
            if (_admission == AdmissionState.Ended)
            {
                return false;
            }

            _admission = AdmissionState.Ended;

            // The callers of what still waits behind an earlier write are told that it failed.
            Socket?.RefuseMessages();
            _rejectUnbound = _captureUnbound();
            _ended.TrySetResult(true);
            if (settle)
            {
                Settle();
            }

            return true;
        }

        /// <summary>
        /// Rejects the requests that belonged to no session when this one ended. An application has
        /// registered them itself, and they went out on this socket if on any. Those registered later
        /// are the next session's. Does something once.
        /// </summary>
        public void RejectUnbound(Exception error) => Interlocked.Exchange(ref _rejectUnbound, null)?.Invoke(error);

        /// <summary>Lets the reconnect loop go on.</summary>
        public void Settle() => _settled.TrySetResult(true);

        /// <summary>Records that the admission step has returned, possibly long after it was given up.</summary>
        public void MarkStepReturned() => _stepReturned.TrySetResult(true);

        /// <summary>
        /// Cancels the token of the step when the session ends and disposes its source when the step
        /// has returned as well.
        /// </summary>
        /// <remarks>
        /// A task of its own rather than a call at each place that ends a session. The callbacks
        /// belong to the library and can block or throw: here they hold neither a lock nor the
        /// semaphore of the connection attempt, and no path can forget them.
        /// </remarks>
        private async Task ReleaseStepTokenAsync()
        {
            await _ended.Task.ConfigureAwait(false);
            try
            {
                _stepCancellation.Cancel();
            }
            catch (Exception callbackError)
            {
                Debug.WriteLine($"{DateTime.Now}A callback on the token of the admission step threw: {callbackError.Message}");
            }

            await _stepReturned.Task.ConfigureAwait(false);
            _stepCancellation.Dispose();
        }

        /// <summary>
        /// Task that completes when this session's OnDisconnected callback has finished.
        /// </summary>
        public Task Completion => _completionTcs.Task;

        /// <param name="socket">The socket of the session.</param>
        /// <param name="generation">The transition it is opened under.</param>
        /// <param name="captureUnbound">
        /// Called once, when the session ends and under the transition lock: takes down the requests
        /// that are bound to no session and returns what rejects them.
        /// </param>
        public ConnectionSession(WebSocketClient socket, long generation, Func<Action<Exception>> captureUnbound)
        {
            SessionId = Interlocked.Increment(ref _sessionIdCounter);
            Generation = generation;
            _captureUnbound = captureUnbound;
            Socket = socket;
            IsIntentionalDisconnect = false;
            IsRetiring = false;
            _completionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            StepToken = _stepCancellation.Token;
            _ = ReleaseStepTokenAsync();
        }
        
        /// <summary>
        /// Claims the right to announce that this session has ended, for the first caller only.
        /// </summary>
        /// <remarks>
        /// Several paths retire a session and more than one of them can reach the announcement:
        /// a deliberate retirement (ChangeServer, fast reconnect) races the socket's own close
        /// callback. The consumer must hear about the session once, so the guard belongs to the
        /// session rather than to any one of those paths.
        /// </remarks>
        /// <returns><c>true</c> for the caller that won; <c>false</c> for every later one.</returns>
        public bool TryMarkEndNotified()
        {
            return Interlocked.Exchange(ref _endNotified, value: 1) == 0;
        }

        /// <summary>
        /// Marks this session as retiring. Callbacks from retiring sessions are ignored.
        /// </summary>
        public void MarkAsRetiring()
        {
            IsRetiring = true;
            IsIntentionalDisconnect = true;
            Socket?.SetIntentionalDisconnect();
        }
        
        /// <summary>
        /// Signals that this session has completed its cleanup.
        /// Called after OnDisconnected has run.
        /// </summary>
        public void CompleteSession()
        {
            _completionTcs.TrySetResult(true);
        }
        
        /// <summary>
        /// Initiates graceful close of this session's socket.
        /// Does not block - cleanup happens asynchronously.
        /// </summary>
        public async Task GracefulCloseAsync()
        {
            var socket = Socket;
            if (socket == null)
            {
                CompleteSession();
                return;
            }
            
            try
            {
                await socket.InitiateGracefulCloseAsync().ConfigureAwait(false);
            }
            catch
            {
                // Swallow exceptions - this is background cleanup
            }
            finally
            {
                // Session completion is signaled by OnceClose callback, not here
                // (unless socket was null)
            }
        }
        
        /// <summary>
        /// Clears the socket reference. Call after session cleanup.
        /// </summary>
        public void ClearSocket()
        {
            Socket = null;
        }
    }
}
