using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Methods;

namespace XahauReplayTool;

/// <summary>Where answers come from when the store has none.</summary>
internal interface INode
{
    /// <summary>Sends a request, with its <c>command</c>, and gives the result object of the answer.</summary>
    Task<JsonObject> AskAsync(JsonObject request, CancellationToken token);
}

/// <summary>The node refused too often, or does not answer: the run ends and can be started again later.</summary>
internal sealed class NodeRefusedException : Exception
{
    internal NodeRefusedException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A public node over JSON-RPC. It is asked one request at a time and at most one a second. Each refusal for load halves
/// that pace, <see cref="AnswersToRecover"/> answers without one take the last halving back, and with eight of them not
/// taken back the node is left alone.
/// </summary>
internal sealed class HttpNode : INode
{
    private const string Agent = "ledger-replay-tool";
    private const int MaxRefusals = 8;

    internal const int AnswersToRecover = 200;

    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _one = new(1);
    private readonly Stopwatch _sinceLast = new();
    private int _refusals;
    private int _answersSinceRefusal;

    internal HttpNode(HttpClient http, Uri url, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _url = url;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The least time from one request to the next.</summary>
    internal TimeSpan Interval { get; private set; } = TimeSpan.FromSeconds(1);

    public async Task<JsonObject> AskAsync(JsonObject request, CancellationToken token)
    {
        JsonObject parameters = (JsonObject)request.DeepClone();
        string command = parameters["command"]!.GetValue<string>();
        parameters.Remove("command");
        string body = new JsonObject { ["method"] = command, ["params"] = new JsonArray(parameters) }.ToJsonString();

        await _one.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int silent = 0;
            while (true)
            {
                if (_refusals >= MaxRefusals)
                    throw new NodeRefusedException($"The node refused {MaxRefusals} times; it is not asked again.");
                await PauseAsync(token).ConfigureAwait(false);

                try
                {
                    using HttpRequestMessage message = new(HttpMethod.Post, _url)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json"),
                    };
                    message.Headers.UserAgent.ParseAdd(Agent);
                    using HttpResponseMessage response = await _http.SendAsync(message, token).ConfigureAwait(false);
                    if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        await RefusedAsync(token).ConfigureAwait(false);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    string answer = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    JsonObject result = JsonNode.Parse(answer)?["result"] as JsonObject
                        ?? throw new HttpRequestException("The answer has no result.");
                    if (result["error"]?.GetValue<string>() is "slowDown" or "tooBusy")
                    {
                        await RefusedAsync(token).ConfigureAwait(false);
                        continue;
                    }
                    Answered();
                    return result;
                }
                catch (Exception error) when (
                    error is HttpRequestException or IOException or JsonException
                    || (error is OperationCanceledException && !token.IsCancellationRequested))
                {
                    if (++silent >= MaxRefusals)
                        throw new NodeRefusedException($"The node did not answer {command}: {error.Message}");
                    await _delay(TimeSpan.FromSeconds(5 * silent), token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task PauseAsync(CancellationToken token)
    {
        if (_sinceLast.IsRunning && _sinceLast.Elapsed < Interval)
            await _delay(Interval - _sinceLast.Elapsed, token).ConfigureAwait(false);
        _sinceLast.Restart();
    }

    private void Answered()
    {
        if (_refusals == 0 || ++_answersSinceRefusal < AnswersToRecover)
            return;
        _answersSinceRefusal = 0;
        _refusals--;
        Interval /= 2;
    }

    private async Task RefusedAsync(CancellationToken token)
    {
        _answersSinceRefusal = 0;
        _refusals++;
        Interval *= 2;
        await _delay(TimeSpan.FromSeconds(5 * _refusals), token).ConfigureAwait(false);
    }
}

/// <summary>
/// What a node has answered, in a folder: one file of compressed JSON lines for each scope, a ledger or the history of
/// an account. Nothing is asked twice. Without a node, what is not there is an error.
/// </summary>
internal sealed class AnswerStore
{
    private const string Extension = ".jsonl.gz";

    private readonly string _folder;
    private readonly INode? _node;
    private readonly Dictionary<string, Scope> _scopes = new(StringComparer.Ordinal);

    internal AnswerStore(string folder, INode? node)
    {
        _folder = folder;
        _node = node;
    }

    /// <summary>Told each answer that is given, with its scope and request.</summary>
    internal Action<string, JsonObject, JsonObject>? Used { get; set; }

    private sealed class Scope
    {
        internal Dictionary<string, (JsonObject Request, JsonObject Answer)> Answers { get; } = new(StringComparer.Ordinal);

        internal bool IsChanged { get; set; }
    }

    internal async Task<JsonObject> AskAsync(string scope, JsonObject request, CancellationToken token)
    {
        string key = Canonical(request);
        if (Of(scope).Answers.TryGetValue(key, out (JsonObject Request, JsonObject Answer) kept))
        {
            Used?.Invoke(scope, request, kept.Answer);
            return (JsonObject)kept.Answer.DeepClone();
        }
        if (_node is null)
            throw new InvalidOperationException($"The store has no answer to {key} and there is no node to ask.");

        JsonObject answer = await _node.AskAsync(request, token).ConfigureAwait(false);
        if (StaysTrue(request, answer))
            Keep(scope, request, answer);
        Used?.Invoke(scope, request, answer);
        return (JsonObject)answer.DeepClone();
    }

    // Kept is what stays true and the library takes: a result of a validated ledger, and that an object is not there,
    // in the ledger that was asked for. Anything else may be better on the next try.
    private static bool StaysTrue(JsonObject request, JsonObject answer)
    {
        string? error = answer["error"]?.GetValue<string>();
        bool? validated = answer["validated"]?.GetValue<bool>();
        string? named = (answer["ledger_hash"] ?? answer["request"]?["ledger_hash"])?.GetValue<string>();
        if (request["ledger_hash"]?.GetValue<string>() is { } asked && !string.Equals(asked, named, StringComparison.OrdinalIgnoreCase))
            return false;
        return error switch
        {
            null => validated == true,
            "entryNotFound" => validated != false && (named is not null || answer["ledger_index"] is not null),
            _ => false,
        };
    }

    internal void Keep(string scope, JsonObject request, JsonObject answer)
    {
        Scope held = Of(scope);
        held.Answers[Canonical(request)] = ((JsonObject)request.DeepClone(), (JsonObject)answer.DeepClone());
        held.IsChanged = true;
    }

    /// <summary>Writes what is new, each file at once, and forgets what was read.</summary>
    internal void Flush()
    {
        foreach ((string name, Scope scope) in _scopes.Where(pair => pair.Value.IsChanged))
        {
            Directory.CreateDirectory(_folder);
            string path = PathOf(name);
            string written = path + ".new";
            using (GZipStream zip = new(File.Create(written), CompressionLevel.SmallestSize))
            using (StreamWriter writer = new(zip, new UTF8Encoding(false)))
            {
                foreach ((JsonObject request, JsonObject answer) in scope.Answers.Values)
                {
                    writer.Write(new JsonObject { ["request"] = request.DeepClone(), ["answer"] = answer.DeepClone() }.ToJsonString());
                    writer.Write('\n');
                }
            }
            File.Move(written, path, true);
        }
        _scopes.Clear();
    }

    /// <summary>The scopes whose name begins so, in the order of their names.</summary>
    internal IReadOnlyList<string> Scopes(string prefix)
        => (Directory.Exists(_folder) ? Directory.GetFiles(_folder, prefix + "*" + Extension) : [])
            .Select(path => Path.GetFileName(path)[..^Extension.Length])
            .Union(_scopes.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>What a scope holds.</summary>
    internal IReadOnlyList<(JsonObject Request, JsonObject Answer)> Read(string scope) => Of(scope).Answers.Values.ToList();

    private string PathOf(string scope) => Path.Combine(_folder, scope + Extension);

    private Scope Of(string name)
    {
        if (_scopes.TryGetValue(name, out Scope? scope))
            return scope;

        scope = new Scope();
        if (File.Exists(PathOf(name)))
        {
            using GZipStream zip = new(File.OpenRead(PathOf(name)), CompressionMode.Decompress);
            using StreamReader reader = new(zip, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                JsonObject one = JsonNode.Parse(line)!.AsObject();
                JsonObject request = one["request"]!.AsObject();
                scope.Answers[Canonical(request)] = (request, one["answer"]!.AsObject());
            }
        }
        _scopes.Add(name, scope);
        return scope;
    }

    private static string Canonical(JsonNode? node) => node switch
    {
        JsonObject value => "{" + string.Join(',', value.OrderBy(member => member.Key, StringComparer.Ordinal)
            .Select(member => JsonSerializer.Serialize(member.Key) + ":" + Canonical(member.Value))) + "}",
        JsonArray list => "[" + string.Join(',', list.Select(Canonical)) + "]",
        null => "null",
        _ => node.ToJsonString(),
    };
}

/// <summary>
/// A client of the library over the store, so that the replay loads with the loader of the library. It answers
/// requests and knows its network; nothing else is asked of it by a load.
/// </summary>
public class StoreClient : DispatchProxy
{
    private static readonly MethodInfo Respond =
        typeof(StoreClient).GetMethod(nameof(RespondAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private AnswerStore _store = null!;
    private string _scope = "";
    private Action<XahauRequest, JsonObject>? _seen;

    internal static IXahauClient Create(AnswerStore store, string scope, Action<XahauRequest, JsonObject>? seen = null)
    {
        IXahauClient client = Create<IXahauClient, StoreClient>();
        StoreClient proxy = (StoreClient)(object)client;
        proxy._store = store;
        proxy._scope = scope;
        proxy._seen = seen;
        return client;
    }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == "get_" + nameof(IXahauClient.Network))
            return XahauNetwork.Mainnet;
        if (targetMethod?.Name == nameof(IXahauClient.Request) && args?[0] is XahauRequest request)
            return Respond.MakeGenericMethod(targetMethod.GetGenericArguments()).Invoke(this, [request, args[1]]);
        throw new NotSupportedException($"The client of the store has no {targetMethod?.Name}.");
    }

    private async Task<XahauResponse<T>> RespondAsync<T>(XahauRequest request, CancellationToken token)
    {
        // As XahauClient writes it (XahauClient.Request), so that what a node gets is the same.
        JsonObject json = JsonSerializer.SerializeToNode(request, request.GetType(), XahauJsonOptions.Default)!.AsObject();
        if (request is XahauApiRequest method)
            method.Complete(json, XahauNetwork.Mainnet);

        JsonObject answer = await _store.AskAsync(_scope, json, token).ConfigureAwait(false);
        _seen?.Invoke(request, answer);
        byte[] bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
        if (answer["error"] is not null)
            throw new XahauNodeException(XahauRawJson.Own(bytes));
        return new XahauResponse<T>(JsonSerializer.Deserialize<T>(bytes, XahauJsonOptions.Default)!);
    }
}
