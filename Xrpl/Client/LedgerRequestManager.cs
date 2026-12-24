using NBitcoin.Protocol;

using System;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Subscriptions;

using TimeoutException = Xrpl.Client.Exceptions.TimeoutException;
using Timer = System.Timers.Timer;

namespace Xrpl.Client
{
    public partial class RequestManager
    {
        private readonly ConcurrentDictionary<Guid, Timer> timeoutsAwaitingResponse = new ConcurrentDictionary<Guid, Timer>();
        private readonly ConcurrentDictionary<Guid, TaskInfo> promisesAwaitingResponse = new ConcurrentDictionary<Guid, TaskInfo>();

        /// <summary>
        /// </summary>
        public void Resolve(Guid id, BaseResponse response)
        {
            if (!promisesAwaitingResponse.TryGetValue(id, out var taskInfo) || taskInfo == null)
            {
                // Nothing to clean up: a request removes its own timer however it finishes, and a
                // timer under this id may already belong to a new request that reused it.
                Debug.WriteLine($"Resolve called for non-existent promise {id} (likely already cancelled/timed out)");
                return;
            }

            DisposeTimeout(id, taskInfo);

            object deserialized;
            try
            {
                deserialized = DeserializeResult(response.RawResult, taskInfo.Type);
            }
            catch (Exception ex)
            {
                var error = new XrplException($"Failed to deserialize response for request {id}: {ex.Message}", ex);
                this.RejectOwned(id, taskInfo, error);
                throw;  // re-throw so IOnMessageFastPath also logs via OnError
            }

            // The id is released before the caller is woken: a caller that sends its next request
            // with the same id (a reused request object, as marker pagination does) must not find
            // this one still registered.
            this.DeletePromise(id, taskInfo);
            CompleteWithResult(taskInfo, new ResolvedResponse(deserialized, response));
        }

        /// <summary>
        /// Rejects a pending request with the specified exception.
        /// Safe to call even if the promise no longer exists (e.g., already resolved).
        /// The exception is automatically "observed" to prevent UnobservedTaskException 
        /// from being raised in consuming applications like DaddyWallet.
        /// </summary>
        public void Reject<T>(Guid id, T error) where T : Exception
        {
            if (!promisesAwaitingResponse.TryGetValue(id, out var taskInfo) || taskInfo == null)
            {
                Debug.WriteLine($"Reject called for non-existent promise {id} (likely already resolved)");
                return;
            }

            RejectPending(id, taskInfo, error);
        }

        /// <summary>
        /// Rejects <paramref name="owner"/> from its own timer or cancellation callback. Either can
        /// fire after the request has finished, when a caller that reuses the request object may
        /// already have registered a new request under the same id; that one is left alone.
        /// </summary>
        private void RejectOwned(Guid id, TaskInfo owner, Exception error)
        {
            if (promisesAwaitingResponse.TryGetValue(id, out TaskInfo current) && ReferenceEquals(current, owner))
            {
                RejectPending(id, owner, error);
                return;
            }

            DisposeTimeout(id, owner);
        }

        private void RejectPending(Guid id, TaskInfo taskInfo, Exception error)
        {
            DisposeTimeout(id, taskInfo);
            this.DeletePromise(id, taskInfo);
            CompleteWithException(taskInfo, error);

            // Observe the exception to prevent UnobservedTaskException in consuming apps
            // This is critical for MAUI/mobile apps that have global exception handlers
            ObserveTaskException(taskInfo);
        }
        
        /// <summary>
        /// Removes the timeout timer of <paramref name="id"/> and disposes it.
        /// Dispose, not Stop: <see cref="Timer"/> is a finalizable Component, and a stopped but
        /// undisposed one per request piles up on the finalization queue over a long paged run.
        /// </summary>
        private void DisposeTimeout(Guid id)
        {
            if (timeoutsAwaitingResponse.TryRemove(id, out Timer timer))
            {
                timer.Dispose();
            }
        }

        /// <summary>
        /// Removes and disposes the timeout timer of <paramref name="owner"/>, and no other timer
        /// registered under <paramref name="id"/>. A <see cref="TaskInfo"/> built outside this
        /// manager has no timer of its own, and the one under the id is removed.
        /// </summary>
        private void DisposeTimeout(Guid id, TaskInfo owner)
        {
            if (owner.TimeoutTimer is not Timer timer)
            {
                if (owner.CompletionTask is null)
                    DisposeTimeout(id);
                return;
            }

            timeoutsAwaitingResponse.TryRemove(new KeyValuePair<Guid, Timer>(id, timer));
            timer.Dispose();
        }

        /// <summary>
        /// Completes the pending request with a deserialized result, using the typed delegate
        /// captured when the request was created and falling back to reflection for
        /// <see cref="TaskInfo"/> instances built outside this manager.
        /// </summary>
        private static void CompleteWithResult(TaskInfo taskInfo, object result)
        {
            if (taskInfo.SetResult is not null)
            {
                taskInfo.SetResult(result);
                return;
            }

            MethodInfo setResult = taskInfo.TaskCompletionResult.GetType().GetMethod("TrySetResult");
            setResult.Invoke(taskInfo.TaskCompletionResult, new[] { result });
        }

        /// <summary>
        /// Faults the pending request. See <see cref="CompleteWithResult"/> for the fallback rules.
        /// </summary>
        private static void CompleteWithException(TaskInfo taskInfo, Exception error)
        {
            if (taskInfo.SetException is not null)
            {
                taskInfo.SetException(error);
                return;
            }

            MethodInfo setException = taskInfo.TaskCompletionResult.GetType()
                .GetMethod("TrySetException", new Type[] { typeof(Exception) }, null);
            setException.Invoke(taskInfo.TaskCompletionResult, new object[] { error });
        }

        /// <summary>
        /// Observes the exception on a TaskCompletionSource's Task to prevent UnobservedTaskException.
        /// When a Task faults but is never awaited, .NET raises UnobservedTaskException event.
        /// By adding a ContinueWith that reads the exception, we mark it as "observed".
        /// </summary>
        private void ObserveTaskException(TaskInfo taskInfo)
        {
            try
            {
                Task task = taskInfo.CompletionTask;
                if (task == null)
                {
                    // Externally built TaskInfo: fall back to reading the Task property reflectively.
                    PropertyInfo taskProperty = taskInfo.TaskCompletionResult.GetType().GetProperty("Task");
                    if (taskProperty == null) return;

                    task = taskProperty.GetValue(taskInfo.TaskCompletionResult) as Task;
                }

                if (task == null) return;
                
                // Add a continuation that observes the exception (reads it to mark as handled)
                // This prevents UnobservedTaskException from being raised
                task.ContinueWith(t => 
                {
                    // Reading t.Exception marks it as observed
                    _ = t.Exception;
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
            catch
            {
                // Ignore any reflection errors - this is a best-effort operation
            }
        }

        /// <summary>
        /// Rejects all pending requests with the specified exception.
        /// </summary>
        public void RejectAll(Exception error)
        {
            foreach (var id in this.promisesAwaitingResponse.Keys)
            {
                this.Reject(id, error);
            }
        }

        /// <summary>
        /// Rejects all pending requests with OperationCanceledException.
        /// Used for intentional disconnects to avoid logging as Critical errors.
        /// </summary>
        public void RejectAllWithCancellation()
        {
            var cancellationError = new OperationCanceledException("Connection was intentionally closed.");
            foreach (var id in this.promisesAwaitingResponse.Keys)
            {
                this.Reject(id, cancellationError);
            }
        }

        private static string ApplyAdminCredentials(string json, AdminCredentials? credentials)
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
        /// </summary>
        public void DeletePromise(Guid id, TaskInfo taskInfo)
        {
            // Only this request's entry: a request that reused the id may already be registered.
            this.promisesAwaitingResponse.TryRemove(new KeyValuePair<Guid, TaskInfo>(id, taskInfo));
            if (taskInfo.CancellationRegistration is { } reg)
            {
                _ = reg.DisposeAsync();
            }
        }
    }
}
