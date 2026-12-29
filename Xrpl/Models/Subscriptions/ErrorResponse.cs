using System;
using System.ComponentModel;
using System.Text.Json.Serialization;

using Xrpl.Client.Json;
using Xrpl.Client.Json.Converters;

//https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/models/methods/baseMethod.ts
//https://xrpl.org/error-formatting.html#error-formatting
namespace Xrpl.Models.Subscriptions;

public class ErrorResponse : BaseResponse
{
    /// <summary>
    /// A unique code for the type of error that occurred.
    /// </summary>
    [JsonPropertyName("error")]
    public string Error { get; set; }

    /// <summary>
    /// (WebSocket only) The value success indicates the request was successfully received and understood by the server.<br/>
    /// Some client libraries omit this field on success.
    /// </summary>
    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; set; }

    [JsonPropertyName("error_code")]
    public int? ErrorCode { get; set; }

    [JsonPropertyName("error_exception")]
    public string? ErrorException { get; set; }

    /// <summary>
    /// On a <c>txnNotFound</c> from <c>tx</c> asked with <c>min_ledger</c> and <c>max_ledger</c>:
    /// <c>true</c> when the server searched every ledger of that range, so the transaction is in
    /// none of them. <c>false</c> means the range was not proven complete, and proves nothing: the
    /// server may lack a ledger, but rippled also counts only ledgers that hold a transaction, so
    /// one empty ledger in the range is enough. Absent for any other error, and for a <c>tx</c>
    /// asked without a range.
    /// </summary>
    [JsonPropertyName("searched_all")]
    public bool? SearchedAll { get; set; }

    /// <summary>
    /// What <c>validated</c> beside the error says about the ledger that the server has looked in; null when it is not there.
    /// </summary>
    internal bool? SaysValidated { get; private set; }

    // Set-only, like the slices: read from the frame and never written.
    [JsonPropertyName("validated")]
    [JsonInclude]
    internal bool? ValidatedMember
    {
        set => SaysValidated = value;
    }

    /// <summary>
    /// Where the <c>request</c> member sits inside the frame passed to
    /// <see cref="AttachFrame(byte[])"/>.
    /// </summary>
    /// <remarks>
    /// Deliberately not the parsed request: binding it to <see cref="object"/> made
    /// System.Text.Json build a <see cref="System.Text.Json.JsonElement"/> whose pooled backing
    /// array is never returned, on every error response - and <c>Sugar/Submit.cs</c> hits this
    /// branch on every poll of an unconfirmed transaction. Recording bounds costs nothing.
    /// </remarks>
    [JsonPropertyName("request")]
    [JsonConverter(typeof(JsonSliceConverter))]
    [JsonInclude]
    internal JsonSlice RequestSlice
    {
        set => _requestSlice = value;
    }

    private JsonSlice _requestSlice;

    /// <summary>
    /// A copy of the request that prompted this error, exactly as the node echoed it back.
    /// </summary>
    /// <remarks>
    /// Caution: if the original request carried secrets, they are echoed here — same warning as
    /// the field it replaces. <c>admin_password</c> is one of them: the text is the node's own. The texts that
    /// <c>OnWarning</c> and <c>OnServerWarning</c> get have it masked.
    /// </remarks>
    [JsonIgnore]
    public RawJson RawRequest =>
        _frame is null || _requestSlice.IsEmpty
            ? default
            : RawJson.Trusted(_frame, _requestSlice.Offset, _requestSlice.Length);

    /// <inheritdoc/>
    /// <remarks>
    /// Checks <see cref="RequestSlice"/> against the frame before deferring to
    /// <see cref="BaseResponse.AttachFrame(byte[])"/> for <c>result</c> and <c>id</c>, so a frame
    /// that does not fit any of the three recorded slices is rejected here rather than lazily,
    /// inside a consumer's read of <see cref="RawRequest"/>.
    /// </remarks>
    internal override void AttachFrame(byte[] frame)
    {
        if (frame is null)
        {
            throw new ArgumentNullException(nameof(frame));
        }

        ValidateSliceFitsFrame(_requestSlice, frame);
        base.AttachFrame(frame);
    }
}