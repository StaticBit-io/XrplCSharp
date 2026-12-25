using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;

using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Core;
using Xrpl.Models.Subscriptions;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/client/RequestManager.ts

namespace Xrpl.Client
{
    /// <summary>
    /// Manage all the requests made to the websocket, and their async responses
    /// that come in from the WebSocket.Responses come in over the WS connection
    /// after-the-fact, so this manager will tie that response to resolve the
    /// original request.
    /// </summary>
    public class RequestManager : LedgerRequestManager
    {

        public class XrplRequest
        {
            public Guid Id { get; set; }
            public string Message { get; set; }
            public Task<object> Promise { get; set; }
        }

        public class XrplGRequest
        {
            public Guid Id { get; set; }
            public string Message { get; set; }
            public Task<object> Promise { get; set; }
        }

        /// <summary>A request as it will be written, except for the credentials.</summary>
        internal sealed record ComposedRequest(Guid Id, string Json);

        private readonly JsonSerializerOptions serializerOptions = XrplJsonOptions.Default;

        /// <summary>
        /// Stands in for a missing <c>result</c>, matching what deserializing the literal
        /// <c>"{}"</c> used to produce.
        /// </summary>
        private static ReadOnlySpan<byte> EmptyResult => "{}"u8;

        public RequestManager()
        {
        }

        /// <summary>
        /// </summary>
        public void Resolve(Guid id, BaseResponse response) => CoreComplete(id, EnvelopeOf(response), response?._frame);

        /// <inheritdoc/>
        /// <remarks>
        /// The frame is kept rather than sliced away: the envelope records where <c>result</c> sits
        /// inside it, and both the typed deserialization and <see cref="BaseResponse.RawResult"/>
        /// are cut from those bounds. The array is the exact-sized one the receive loop already
        /// allocated, so keeping it costs nothing over what was allocated anyway.
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected override ResponseEnvelope CoreReadEnvelope(byte[] frame)
        {
            ErrorResponse response = JsonSerializer.Deserialize<ErrorResponse>(frame, serializerOptions);
            // A frame that is the bare JSON literal `null` deserializes to a null ErrorResponse
            // rather than throwing - System.Text.Json's contract for a reference type. That is a
            // malformed protocol response (a node or intermediary proxy sending no object at all),
            // not an internal bug, so it must surface as a typed protocol error instead of an NRE
            // out of the next line.
            if (response is null)
            {
                throw new XrplException("Response frame did not contain a JSON object (received JSON null).");
            }

            response.AttachFrame(frame);
            return EnvelopeOf(response);
        }

        // A null comes from a caller of Resolve. It is left to CoreCreateResult, which fails for a
        // request that is pending and rejects it; without such a request nothing happens at all.
        private static ResponseEnvelope EnvelopeOf(BaseResponse response)
        {
            if (response is null)
            {
                return default;
            }

            ErrorResponse error = response as ErrorResponse;
            return new ResponseEnvelope
            {
                Id = TryParseIdAsGuid(response.RawId, out Guid id) ? id : null,
                Type = response.Type,
                Status = response.Status,
                Error = error?.Error,
                HasError = error?.Error is not null || error?.ErrorMessage is not null || error?.ErrorException is not null,
                HasWarnings = response.Warning is not null || response.Warnings is { Count: > 0 },
                ResultOffset = response.ResultBounds.Offset,
                ResultLength = response.ResultBounds.Length,
                Document = response,
            };
        }

        /// <inheritdoc/>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected override object CoreCreateResult(ResponseEnvelope envelope, byte[] frame, Type resultType)
        {
            BaseResponse response = (BaseResponse)envelope.Document;
            return new ResolvedResponse(DeserializeResult(response.RawResult, resultType), response);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// The same exception with a status and without one, so Classify() and a
        /// catch of RippledException see the server's error either way.
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Never)]
        protected override Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame)
        {
            // The message was already deserialized into an ErrorResponse, so the error
            // details are in hand - parsing it a second time only produced an equal copy.
            ErrorResponse response = (ErrorResponse)envelope.Document;
            string detail = response.ErrorMessage ?? response.ErrorException;
            if (response.Status is null)
            {
                detail ??= "Unknown error";
            }

            string message = response.Error is null
                ? detail
                : $"{response.Error} - {detail}";
            return new RippledException(message, response);
        }

        /// <summary>
        /// Converts the <c>result</c> member of a response into the type the request was created
        /// with, parsing it straight out of the frame.
        /// </summary>
        /// <remarks>
        /// The member is not parsed before this point: the envelope only recorded where it sits.
        /// That leaves exactly one parse of the response body, against the UTF-8 the node sent,
        /// with no intermediate document and no pooled array left unreturned.
        /// </remarks>
        private object DeserializeResult(RawJson raw, Type type)
        {
            ReadOnlySpan<byte> json = raw.IsEmpty ? EmptyResult : raw.Span;

            // An explicit `"result": null` arrives as a four-byte literal; it used to reach the
            // requested type as an empty object rather than null, and callers rely on that.
            if (json.SequenceEqual("null"u8))
            {
                json = EmptyResult;
            }

            return JsonSerializer.Deserialize(json, type, serializerOptions);
        }

        // For the text of a timeout: the command and id only, never the body. A request can carry a
        // secret or seed (channel_authorize), and an exception message ends up in logs and crash reports.
        private static string? CommandOf(object request)
        {
            return request switch
            {
                IDictionary<string, object> dictionary when dictionary.TryGetValue("command", out object? value) => value?.ToString(),
                _ => request?.GetType().GetProperty("Command")?.GetValue(request) as string,
            };
        }

        public XrplGRequest CreateGRequest<T, R>(
            R request,
            TimeSpan timeout,
            CancellationToken cancellationToken = default,
            AdminCredentials? adminCredentials = null)
        {
            PendingRequest pending = PrepareG<T, R>(request, timeout, cancellationToken, adminCredentials);
            return new XrplGRequest()
            {
                Id = pending.Id,
                Message = pending.Message,
                Promise = pending.Promise
            };
        }

        internal PendingRequest PrepareG<T, R>(
            R request,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            AdminCredentials? adminCredentials)
        {
            CoreValidateTimeout(timeout);
            return Register<T>(ComposeG(request), request, timeout, cancellationToken, adminCredentials);
        }

        /// <summary>
        /// Writes a request as JSON, without the credentials, and gives it its id. What the caller does with the object
        /// afterwards does not change what is sent.
        /// </summary>
        internal ComposedRequest ComposeG<R>(R request)
        {
            var info = request.GetType().GetProperty("Id");
            object existingId = info.GetValue(request);
            Guid newId = existingId == null ? Guid.NewGuid() : (Guid)existingId;

            info.SetValue(request, newId, null);

            return new ComposedRequest(newId, JsonSerializer.Serialize(request, serializerOptions));
        }

        /// <summary>Puts a composed request into the table.</summary>
        /// <param name="request">Only for the text of a timeout.</param>
        internal PendingRequest Register<T>(
            ComposedRequest composed,
            object request,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            AdminCredentials? adminCredentials) =>
            CoreRegister(
                composed.Id,
                CoreApplyAdminCredentials(composed.Json, adminCredentials),
                () => CommandOf(request),
                typeof(T),
                timeout,
                cancellationToken);

        /// <summary>
        /// </summary>
        public XrplRequest CreateRequest(
            Dictionary<string, object> request,
            TimeSpan timeout,
            CancellationToken cancellationToken = default,
            AdminCredentials? adminCredentials = null)
        {
            PendingRequest pending = Prepare(request, timeout, cancellationToken, adminCredentials);
            return new XrplRequest()
            {
                Id = pending.Id,
                Message = pending.Message,
                Promise = pending.Promise
            };
        }

        internal PendingRequest Prepare(
            Dictionary<string, object> request,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            AdminCredentials? adminCredentials)
        {
            CoreValidateTimeout(timeout);
            return Register<Dictionary<string, object>>(Compose(request), request, timeout, cancellationToken, adminCredentials);
        }

        /// <inheritdoc cref="ComposeG{R}(R)"/>
        internal ComposedRequest Compose(Dictionary<string, object> request)
        {
            var hasId = request.TryGetValue("id", out var id);
            Guid newId = hasId ? (Guid)id : Guid.NewGuid();

            request["id"] = newId;

            return new ComposedRequest(newId, JsonSerializer.Serialize(request, serializerOptions));
        }

        /// <summary>
        /// Handles an incoming response message. Returns a tuple of (response, handled).<br/>
        /// handled=true means the message was matched to a pending request (resolved or rejected).<br/>
        /// handled=false means the id was not found among pending requests — the caller
        /// should treat the message as a stream/follow-up (e.g. path_find async updates).
        /// </summary>
        public (BaseResponse Response, bool Handled) HandleResponse(string message)
        {
            return HandleResponse(Encoding.UTF8.GetBytes(message));
        }

        /// <summary>
        /// Handles a message still in its wire form. This is the socket path.
        /// </summary>
        /// <param name="frame">
        /// The message bytes. Ownership passes to the returned response: it keeps the array and cuts
        /// <see cref="BaseResponse.RawResult"/> from it, so the caller must not reuse or mutate it —
        /// a pooled or ring buffer will silently rewrite a response that was already handed out.
        /// </param>
        public (BaseResponse Response, bool Handled) HandleResponse(byte[] frame)
        {
            (ResponseEnvelope envelope, bool handled) = CoreHandleFrame(frame, sessionId: null);
            return ((BaseResponse)envelope.Document, handled);
        }

        /// <summary>
        /// Parses the <c>id</c> member straight out of its recorded bytes - no intermediate
        /// string, matching how <see cref="DeserializeResult"/> reads <c>result</c> straight out
        /// of the frame.
        /// </summary>
        /// <remarks>
        /// This SDK always sends a <see cref="Guid"/>, which System.Text.Json serializes as a
        /// quoted "D"-format string - the shape <see cref="Utf8Parser"/> expects by default. A
        /// bare JSON number is protocol-legal but never sent by this SDK; it fails the leading-
        /// quote check below and falls through as "not matched", the same outcome
        /// <c>Guid.TryParse</c> on the id's formatted text used to produce for it. An absent or
        /// explicit-null <c>id</c> both leave <see cref="BaseResponse.RawId"/> either empty or not
        /// starting with a quote, so both land here too.
        /// </remarks>
        private static bool TryParseIdAsGuid(RawJson rawId, out Guid id)
        {
            id = default;

            if (rawId.IsEmpty)
            {
                return false;
            }

            ReadOnlySpan<byte> span = rawId.Span;

            // The slice includes the surrounding quotes of a JSON string token (see
            // JsonSliceConverter) - strip them before handing the content to Utf8Parser, which
            // expects bare Guid text, not a JSON string literal.
            if (span.Length < 2 || span[0] != (byte)'"' || span[^1] != (byte)'"')
            {
                return false;
            }

            ReadOnlySpan<byte> content = span[1..^1];

            // bytesConsumed must equal the whole content, not just a valid prefix of it - a
            // partial match (e.g. trailing garbage) is not a real id.
            return Utf8Parser.TryParse(content, out id, out int bytesConsumed)
                && bytesConsumed == content.Length;
        }
    }
}
