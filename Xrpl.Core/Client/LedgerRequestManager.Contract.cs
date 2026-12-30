#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;

using TimeoutException = Xrpl.Client.Exceptions.TimeoutException;
using Timer = System.Timers.Timer;

namespace Xrpl.Core
{
    /// <summary>
    /// The table of the requests in flight: matches each response with its request, and ends a
    /// request that times out, is cancelled or is swept with its connection.
    /// </summary>
    /// <remarks>
    /// Made for the client libraries, not for applications. The members a library overrides are
    /// called synchronously on the receive loop, which gets nothing until they return, and the loops
    /// of a retiring and a new socket can overlap: keep no state between calls.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public abstract partial class LedgerRequestManager
    {
        // Stands in for a missing result of a request the transport made.
        private static ReadOnlySpan<byte> EmptyObject => "{}"u8;

        /// <summary>Creates an empty table.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected LedgerRequestManager()
        {
        }

        /// <summary>
        /// Reads what the transport needs to know about a response.
        /// </summary>
        /// <param name="frame">An array of exact size that nobody reuses; the envelope may keep it.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected virtual ResponseEnvelope CoreReadEnvelope(byte[] frame) => ResponseEnvelope.Read(frame);

        /// <summary>
        /// Makes the value the promise of a request completes with. When it throws, the request is
        /// rejected first, with an <see cref="XrplException"/> that holds the exception.
        /// </summary>
        /// <param name="envelope">The envelope of the response.</param>
        /// <param name="frame">
        /// The frame the response came in. Null only for a response that was given to
        /// <see cref="CoreComplete"/> without one.
        /// </param>
        /// <param name="resultType">The type the request was registered with.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected abstract object? CoreCreateResult(ResponseEnvelope envelope, byte[]? frame, Type resultType);

        /// <summary>
        /// Makes the exception for a response in which the node reports an error. When it throws, the
        /// request is rejected first, as with <see cref="CoreCreateResult"/>.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected abstract Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame);

        /// <summary>
        /// Completes or rejects the request a frame answers.
        /// </summary>
        /// <param name="frame">An array of exact size that nobody reuses.</param>
        /// <param name="sessionId">
        /// The session whose socket the frame came from, or null when it did not come from a socket.
        /// </param>
        /// <returns>
        /// The envelope, and whether a request with its id was pending. If none was, the frame is a
        /// stream message or a follow-up, such as an update of <c>path_find</c>.
        /// </returns>
        // A caller can use an id again, and a retiring socket still delivers. So a frame answers only a
        // request of its own session. A request that no connection prepared has none and takes any
        // frame, and a frame that names no session answers any request.
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected internal (ResponseEnvelope Envelope, bool Handled) CoreHandleFrame(byte[] frame, long? sessionId) =>
            HandleFrame(frame, sessionId, boundOnly: false);

        /// <summary><see cref="CoreHandleFrame"/>.</summary>
        /// <param name="boundOnly">
        /// Leaves alone a request that is bound to no session. For a session without a verdict, which may
        /// answer nothing but its own requests.
        /// </param>
        internal (ResponseEnvelope Envelope, bool Handled) HandleFrame(byte[] frame, long? sessionId, bool boundOnly)
        {
            ResponseEnvelope envelope = CoreReadEnvelope(frame);

            if (envelope.Id is not Guid id)
            {
                return (envelope, false);
            }

            // Looked up once. The members below run code of the library and of the application, and
            // meanwhile the request can end and another one take its id: that one is left alone.
            if (!promisesAwaitingResponse.TryGetValue(id, out TaskInfo? taskInfo))
            {
                return (envelope, false);
            }

            if (sessionId is long from && (taskInfo.SessionId is long preparedFor ? from != preparedFor : boundOnly))
            {
                return (envelope, false);
            }

            if (envelope.Status is null && !envelope.HasError)
            {
                ResponseFormatException responseError = new ResponseFormatException("Response has no status");
                this.RejectOwned(id, taskInfo, responseError);
                return (envelope, true);
            }

            if (envelope.Status is null or "error")
            {
                Exception error;
                try
                {
                    error = CoreCreateNodeError(envelope, frame);
                }
                catch (Exception ex)
                {
                    this.RejectOwned(id, taskInfo, new XrplException($"Failed to read the error of request {id}: {ex.Message}", ex));
                    throw;
                }

                this.RejectOwned(id, taskInfo, error);
                return (envelope, true);
            }

            if (envelope.Status != "success")
            {
                XrplException error = new XrplException($"unrecognized response.status: ${envelope.Status}");
                this.RejectOwned(id, taskInfo, error);
                return (envelope, true);
            }

            this.Complete(id, taskInfo, envelope, frame);
            return (envelope, true);
        }

        /// <summary>
        /// Completes a request with a response that did not come through
        /// <see cref="CoreHandleFrame"/>. Does nothing when no request is pending under the id.
        /// </summary>
        /// <param name="id">The id of the request.</param>
        /// <param name="envelope">The envelope of the response.</param>
        /// <param name="frame">The frame, or null when there is none.</param>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected void CoreComplete(Guid id, ResponseEnvelope envelope, byte[]? frame)
        {
            if (!promisesAwaitingResponse.TryGetValue(id, out TaskInfo? taskInfo) || taskInfo == null)
            {
                // Nothing to clean up: a request removes its own timer however it finishes, and a
                // timer under this id may already belong to a new request that reused it.
                Debug.WriteLine($"Resolve called for non-existent promise {id} (likely already cancelled/timed out)");
                return;
            }

            this.Complete(id, taskInfo, envelope, frame);
        }

        private void Complete(Guid id, TaskInfo taskInfo, ResponseEnvelope envelope, byte[]? frame)
        {
            DisposeTimeout(id, taskInfo);

            object? result;
            try
            {
                result = taskInfo.IsCoreRequest
                    ? ReadCoreResult(envelope, frame)
                    : CoreCreateResult(envelope, frame, taskInfo.Type);
            }
            catch (Exception ex)
            {
                XrplException error = new XrplException($"Failed to deserialize response for request {id}: {ex.Message}", ex);
                this.RejectOwned(id, taskInfo, error);
                throw;  // re-throw so IOnMessageFastPath also logs via OnError
            }

            // The id is released before the caller is woken: a caller that sends its next request
            // with the same id (a reused request object, as marker pagination does) must not find
            // this one still registered.
            this.DeletePromise(id, taskInfo);
            CompleteWithResult(taskInfo, result);
        }

        /// <summary>
        /// The result of a request the transport made itself: an object. A missing one and a null
        /// count as an empty object, anything else is a failure. Without a frame the bounds point
        /// nowhere, and the result counts as missing.
        /// </summary>
        private static object ReadCoreResult(ResponseEnvelope envelope, byte[]? frame)
        {
            ReadOnlySpan<byte> json = frame is null
                ? default
                : new ReadOnlySpan<byte>(frame, envelope.ResultOffset, envelope.ResultLength);
            if (json.IsEmpty || json.SequenceEqual("null"u8))
            {
                json = EmptyObject;
            }

            Utf8JsonReader reader = new Utf8JsonReader(json);
            JsonElement result = JsonElement.ParseValue(ref reader);
            if (result.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Expected StartObject token");
            }

            return result;
        }

        /// <summary>
        /// Refuses a timeout that is neither positive nor infinite.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The timeout is not usable.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected static void CoreValidateTimeout(TimeSpan timeout)
        {
            if (timeout != System.Threading.Timeout.InfiniteTimeSpan && timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout),
                    $"Timeout must be positive or Timeout.InfiniteTimeSpan, but was {timeout.TotalSeconds:F1}s");
            }
        }

        /// <summary>
        /// Adds rippled's admin credentials to an already serialized request.
        /// </summary>
        /// <remarks>
        /// Applied to the serialized JSON rather than to the request object so that the credentials
        /// never end up in the request instance that error messages are built from.
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected static string CoreApplyAdminCredentials(string json, AdminCredentials? credentials)
        {
            if (credentials is null)
            {
                return json;
            }

            if (JsonNode.Parse(json) is not JsonObject request)
            {
                return json;
            }

            request["admin_user"] = credentials.User;
            request["admin_password"] = credentials.Password;
            return request.ToJsonString();
        }

        /// <summary>
        /// Puts a request into the table and starts its timeout.
        /// </summary>
        /// <param name="id">The id that stands in <paramref name="message"/>.</param>
        /// <param name="message">The JSON to write.</param>
        /// <param name="command">
        /// Gives the command for the text of a timeout; the body never goes there. Called only when the
        /// timeout expires, on the thread of the timer. If it is null, gives null or throws, the text
        /// says <c>unknown</c>.
        /// </param>
        /// <param name="resultType">What <see cref="CoreCreateResult"/> is asked for.</param>
        /// <param name="timeout">Positive, or <see cref="Timeout.InfiniteTimeSpan"/>.</param>
        /// <param name="cancellationToken">Rejects the request when it is cancelled.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not usable.</exception>
        /// <exception cref="XrplException">A request with this id is pending already.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected PendingRequest CoreRegister(
            Guid id,
            string message,
            Func<string?>? command,
            Type resultType,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Register(id, message, command, resultType, isCoreRequest: false, timeout, cancellationToken);

        // The session the transport prepares a request for, while the library's code for that runs, and the
        // table it goes into: that code can call an application, which may register a request of its own
        // elsewhere. The code is synchronous, so the thread says which session it is. An entry has to be in the
        // table with its session from the first moment: a late frame of a retired socket can carry a
        // reused id.
        [ThreadStatic]
        private static (LedgerRequestManager Manager, long? SessionId) _preparing;

        /// <summary>
        /// Runs <paramref name="create"/>; what it registers here is bound to <paramref name="sessionId"/>.
        /// </summary>
        internal PendingRequest PrepareFor(long? sessionId, Func<PendingRequest> create)
        {
            (LedgerRequestManager, long?) before = _preparing;
            _preparing = (this, sessionId);
            PendingRequest request;
            try
            {
                request = create();
            }
            finally
            {
                _preparing = before;
            }

            // Registered on another thread, against the contract, or in a table that a user has put in
            // the place of this one. Late, but before anything is written.
            request.Entry.SessionId ??= sessionId;
            return request;
        }

        /// <summary>
        /// Registers a request the transport makes on its own behalf. Its promise completes with a
        /// <see cref="JsonElement"/> that is an object, and the library does not see its result.
        /// </summary>
        internal PendingRequest RegisterCore(
            string command,
            JsonObject? parameters,
            TimeSpan timeout,
            AdminCredentials? credentials,
            CancellationToken cancellationToken)
        {
            Guid id = Guid.NewGuid();
            JsonObject request = new JsonObject { ["command"] = command, ["id"] = id };
            if (parameters is not null)
            {
                foreach (KeyValuePair<string, JsonNode?> parameter in parameters)
                {
                    request[parameter.Key] = parameter.Value?.DeepClone();
                }
            }

            string message = CoreApplyAdminCredentials(request.ToJsonString(), credentials);
            return Register(id, message, () => command, typeof(JsonElement), isCoreRequest: true, timeout, cancellationToken);
        }

        // A command that cannot be read must not cost the request its timeout.
        private static string DescribeCommand(Func<string?>? command)
        {
            try
            {
                return command?.Invoke() ?? "unknown";
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Reading the command of a request failed: {ex.Message}");
                return "unknown";
            }
        }

        private PendingRequest Register(
            Guid id,
            string message,
            Func<string?>? command,
            Type resultType,
            bool isCoreRequest,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            CoreValidateTimeout(timeout);

            TaskCompletionSource<object> task = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskInfo taskInfo = new TaskInfo();
            taskInfo.TaskId = id;
            taskInfo.TaskCompletionResult = task;
            taskInfo.SetResult = result => task.TrySetResult(result);
            taskInfo.SetException = error => task.TrySetException(error);
            taskInfo.CompletionTask = task.Task;
            taskInfo.RemoveUponCompletion = true;
            taskInfo.Type = resultType;
            taskInfo.IsCoreRequest = isCoreRequest;
            taskInfo.SessionId = ReferenceEquals(_preparing.Manager, this) ? _preparing.SessionId : null;

            if (!promisesAwaitingResponse.TryAdd(id, taskInfo))
            {
                throw new XrplException($"Response with id '{id}' is already pending");
            }

            if (cancellationToken.CanBeCanceled)
            {
                CancellationTokenRegistration registration = cancellationToken.Register(() =>
                {
                    try
                    {
                        this.RejectOwned(id, taskInfo, new OperationCanceledException("Request was cancelled"));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"CancellationToken callback error: {ex.Message}");
                    }
                });
                taskInfo.CancellationRegistration = registration;

                // An already cancelled token runs its callback inline, so Reject completed and
                // removed the promise before the registration was stored — nothing would ever
                // dispose it.
                if (!promisesAwaitingResponse.ContainsKey(id))
                {
                    _ = registration.DisposeAsync();
                }
            }

            if (timeout != System.Threading.Timeout.InfiniteTimeSpan)
            {
                Timer timer = new Timer(timeout.TotalMilliseconds);
                timer.AutoReset = false;
                timer.Elapsed += (sender, e) =>
                {
                    try
                    {
                        this.RejectOwned(id, taskInfo, new TimeoutException($"Timeout for request '{DescribeCommand(command)}' with id {id}"));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Timer.Elapsed Reject error (already resolved?): {ex.Message}");
                    }
                };
                timer.Start();
                timeoutsAwaitingResponse.TryAdd(id, timer);

                // Published only once started: a cancellation that disposed it before Start would
                // make the request throw instead of returning its already completed promise.
                taskInfo.TimeoutTimer = timer;

                // Same inline-cancellation case: the request may already be finished, and the
                // Reject that finished it ran before this timer existed, so it had nothing to
                // remove. Whatever is registered under this id now belongs to a request that is
                // already gone.
                if (!promisesAwaitingResponse.TryGetValue(id, out TaskInfo? registered) || !ReferenceEquals(registered, taskInfo))
                {
                    DisposeTimeout(id, taskInfo);
                }
            }

            return new PendingRequest(this, taskInfo, id, message, task.Task);
        }
    }
}
