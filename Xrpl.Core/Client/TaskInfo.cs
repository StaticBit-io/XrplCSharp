using System;
using System.Threading;
using System.Threading.Tasks;

namespace Xrpl.Client
{
    public class TaskInfo
    {
        public Guid TaskId { get; set; }

        public Type Type { get; set; }

        public object TaskCompletionResult { get; set; }

        /// <summary>
        /// Completes <see cref="TaskCompletionResult"/> with a deserialized result. Set when the
        /// request is created, so the response path does not have to reach for the strongly typed
        /// TrySetResult through reflection. Null for externally built instances.
        /// </summary>
        public Func<object, bool> SetResult { get; set; }

        /// <summary>
        /// Faults <see cref="TaskCompletionResult"/>. Set when the request is created; null for
        /// externally built instances.
        /// </summary>
        public Func<Exception, bool> SetException { get; set; }

        /// <summary>
        /// The task behind <see cref="TaskCompletionResult"/>, used to observe faults without
        /// reflection. Null for externally built instances.
        /// </summary>
        public Task CompletionTask { get; set; }

        public bool RemoveUponCompletion { get; set; }

        public CancellationTokenRegistration? CancellationRegistration { get; set; }

        /// <summary>
        /// The request's timeout timer, so that it is removed only while it is this request's: a
        /// request that reuses the id may have registered its own under the same key.
        /// </summary>
        internal System.Timers.Timer TimeoutTimer { get; set; }

        /// <summary>
        /// Whether the transport itself made the request. This flag alone keeps its response away
        /// from the library that reads results; the result type says nothing, since a caller may
        /// ask for the same one.
        /// </summary>
        internal bool IsCoreRequest { get; set; }

        /// <summary>
        /// The session the request was prepared for, or null when it did not come from a connection.
        /// A frame of another session does not answer it.
        /// </summary>
        internal long? SessionId { get; set; }

        public TaskInfo()
        {
            RemoveUponCompletion = true;
        }
    }
}
