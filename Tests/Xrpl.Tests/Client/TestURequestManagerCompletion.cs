using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// What code of an application meets when the table of requests calls it: a converter that ends
    /// its own request and starts another one under the same id, and a command that is read for the
    /// text of a timeout.
    /// </summary>
    [TestClass]
    public class TestURequestManagerCompletion
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUIdReusedInsideAConverter_LeavesTheNewRequestAlone(bool converterThrows)
        {
            RequestManager manager = new RequestManager();
            using CancellationTokenSource cts = new CancellationTokenSource();
            CountedRequest request = new CountedRequest { Id = Guid.NewGuid() };
            RequestManager.XrplGRequest first = manager.CreateGRequest<HookedResult, CountedRequest>(request, Timeout.InfiniteTimeSpan, cts.Token);
            RequestManager.XrplGRequest second = null;
            byte[] frame = Encoding.UTF8.GetBytes($"{{\"id\":\"{first.Id}\",\"status\":\"success\",\"result\":{{}}}}");

            HookedResultConverter.Hook = () =>
            {
                HookedResultConverter.Hook = null;
                cts.Cancel();
                second = manager.CreateGRequest<HookedResult, CountedRequest>(request, Timeout.InfiniteTimeSpan);
                if (converterThrows)
                {
                    throw new InvalidOperationException("converter");
                }
            };

            if (converterThrows)
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => manager.HandleResponse(frame));
            }
            else
            {
                Assert.IsTrue(manager.HandleResponse(frame).Handled);
            }

            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => first.Promise);
            Assert.AreEqual(first.Id, second.Id);
            Assert.IsFalse(second.Promise.IsCompleted, "the new request was ended by the answer to the old one");

            // It is still in the table: its own answer completes it.
            Assert.IsTrue(manager.HandleResponse(frame).Handled);
            await second.Promise.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [TestMethod]
        public async Task TestUCommandOfARequest_IsReadOnlyWhenTheTimeoutExpires()
        {
            RequestManager manager = new RequestManager();
            CountedRequest answered = new CountedRequest();
            CountedRequest late = new CountedRequest();

            RequestManager.XrplGRequest first = manager.CreateGRequest<Dictionary<string, object>, CountedRequest>(answered, TimeSpan.FromSeconds(30));
            manager.HandleResponse($"{{\"id\":\"{first.Id}\",\"status\":\"success\",\"result\":{{}}}}");
            await first.Promise;
            RequestManager.XrplGRequest second = manager.CreateGRequest<Dictionary<string, object>, CountedRequest>(late, TimeSpan.FromMilliseconds(500));
            int before = late.Reads;

            Xrpl.Client.Exceptions.TimeoutException timeout =
                await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(() => second.Promise);

            Assert.AreEqual(0, answered.Reads);
            Assert.AreEqual(0, before);
            Assert.AreEqual(1, late.Reads);
            Assert.AreEqual($"Timeout for request 'counted' with id {second.Id}", timeout.Message);
        }

        [TestMethod]
        public async Task TestUCommandInADictionary_IsReadOnlyWhenTheTimeoutExpires()
        {
            RequestManager manager = new RequestManager();
            CountedText command = new CountedText();

            RequestManager.XrplRequest request = manager.CreateRequest(
                new Dictionary<string, object> { ["command"] = command }, TimeSpan.FromMilliseconds(500));
            int before = command.Reads;

            Xrpl.Client.Exceptions.TimeoutException timeout =
                await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(() => request.Promise);

            Assert.AreEqual(0, before);
            Assert.AreEqual(1, command.Reads);
            Assert.AreEqual($"Timeout for request 'counted' with id {request.Id}", timeout.Message);
        }

        internal sealed class CountedRequest
        {
            private int _reads;

            [JsonPropertyName("id")]
            public Guid? Id { get; set; }

            /// <summary>Not serialized, so that only the text of a timeout reads it.</summary>
            [JsonIgnore]
            public string Command
            {
                get
                {
                    Interlocked.Increment(ref _reads);
                    return "counted";
                }
            }

            [JsonIgnore]
            public int Reads => Volatile.Read(ref _reads);
        }

        internal sealed class CountedText
        {
            private int _reads;

            [JsonIgnore]
            public int Reads => Volatile.Read(ref _reads);

            public override string ToString()
            {
                Interlocked.Increment(ref _reads);
                return "counted";
            }
        }

        [JsonConverter(typeof(HookedResultConverter))]
        internal sealed class HookedResult
        {
        }

        internal sealed class HookedResultConverter : JsonConverter<HookedResult>
        {
            /// <summary>Runs on the thread that hands the frame in, which is the thread of the test.</summary>
            [ThreadStatic]
            internal static Action Hook;

            public override HookedResult Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                reader.Skip();
                Hook?.Invoke();
                return new HookedResult();
            }

            public override void Write(Utf8JsonWriter writer, HookedResult value, JsonSerializerOptions options) =>
                throw new NotSupportedException();
        }
    }
}
