using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

using Xahau.Client;

using Xrpl.Client.Exceptions;

namespace Xahau.Models.Methods;

/// <summary>A page of a long answer.</summary>
public interface IXahauPage
{
    /// <summary>Where the next page starts; <c>null</c> on the last one. It is only ever given back to the node as it is.</summary>
    JsonElement? Marker { get; }

    /// <summary>The hash of the ledger of the page, when the node gave it.</summary>
    string? LedgerHash { get; }

    /// <summary>The index of the ledger of the page, when the node gave it.</summary>
    uint? LedgerIndex { get; }
}

/// <summary>A request whose answer comes in pages.</summary>
/// <typeparam name="TResponse">The type of a page.</typeparam>
public abstract class XahauPagedRequest<TResponse> : XahauLedgerRequest
    where TResponse : IXahauPage
{
    private protected XahauPagedRequest(string command)
        : base(command)
    {
    }

    /// <summary>
    /// How much one page may cover. A node has bounds of its own for each method, which do not bind an administrator, and
    /// several methods count what they look at and not what they return, so that a page can have fewer entries, or none.
    /// </summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; set; }

    /// <summary>The <see cref="IXahauPage.Marker"/> of the previous page; <c>null</c> for the first one.</summary>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; set; }

    /// <summary>Prepares the copy that asks for the first page of a walk.</summary>
    internal virtual void BeginPages()
    {
        // The open ledger changes while its pages are read, and the pages would not fit together.
        if (Ledger == XahauLedgerSpecifier.Current)
            throw new ArgumentException("The pages of the open ledger do not fit together. Read a closed or validated one.");
        Ledger ??= XahauLedgerSpecifier.Validated;
    }

    /// <summary>Refuses a page that does not belong to the walk, or would end it short, before the caller gets it.</summary>
    internal virtual void CheckPage(TResponse page)
    {
    }

    /// <summary>Makes the following requests read the ledger of the first page.</summary>
    internal virtual void Pin(TResponse first)
    {
        if (Ledger!.Name is null)
            return;
        Ledger = first.LedgerHash is string hash ? XahauLedgerSpecifier.Hash(hash)
            : first.LedgerIndex is uint index ? XahauLedgerSpecifier.Index(index)
            : throw new XrplException($"The answer to '{Command}' names no ledger, so its next page cannot be asked for.");
    }
}

/// <summary>Walks the pages of a long answer.</summary>
public static class XahauPaging
{
    /// <summary>Asks for the pages of an answer one after another, all from the ledger of the first one.</summary>
    /// <remarks>
    /// <para>
    /// A page can have no entries and still have a successor: the node counts what it looked at, not what matched. So walk
    /// until the sequence ends, not until a page is empty.
    /// </para>
    /// <para>
    /// Where <see cref="XahauLedgerRequest.Ledger"/> is <c>null</c>, the validated ledger is read. <c>account_tx</c> is
    /// pinned to the range of ledgers of its first page instead.
    /// </para>
    /// <para>
    /// A node keeps a limited history. When it drops the ledger during the walk, or is one of several behind an address
    /// and does not have it, the next request fails with a <see cref="XahauNodeException"/>, such as <c>lgrNotFound</c>.
    /// What was read before is not the whole answer; start again.
    /// </para>
    /// <para>The request is not changed. It can start in the middle, with a <c>Marker</c> and the ledger it came from.</para>
    /// </remarks>
    /// <typeparam name="TResponse">The type of a page.</typeparam>
    /// <param name="client">The client.</param>
    /// <param name="request">The request for the first page.</param>
    /// <param name="cancellationToken">Stops the walk.</param>
    /// <exception cref="ArgumentException">The request asks for the open ledger.</exception>
    /// <exception cref="XahauNodeException">The node answered with an error.</exception>
    /// <exception cref="XrplException">
    /// The node gave a marker it had given before, so that the walk would not end, a first page that names no ledger, a
    /// later page of <c>account_tx</c> has another range than the first (history was lost), or the node does not find the
    /// marker of <c>account_namespace</c> in the namespace.
    /// </exception>
    public static async IAsyncEnumerable<XahauResponse<TResponse>> RequestPages<TResponse>(
        this IXahauClient client,
        XahauPagedRequest<TResponse> request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TResponse : IXahauPage
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        XahauPagedRequest<TResponse> next = (XahauPagedRequest<TResponse>)request.Copy();
        next.BeginPages();
        HashSet<string> seen = new(StringComparer.Ordinal);
        if (next.Marker is JsonElement start)
            seen.Add(start.GetRawText());

        bool first = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            XahauResponse<TResponse> response =
                await client.Request<TResponse>(next, cancellationToken).ConfigureAwait(false);
            TResponse page = response.Result;
            next.CheckPage(page);
            yield return response;

            if (page.Marker is not JsonElement { ValueKind: not JsonValueKind.Null } marker)
                yield break;
            if (!seen.Add(marker.GetRawText()))
                throw new XrplException($"The node repeated a marker of '{next.Command}': the pages do not end.");
            if (first)
            {
                next.Pin(page);
                first = false;
            }
            next.Marker = marker;
        }
    }
}
