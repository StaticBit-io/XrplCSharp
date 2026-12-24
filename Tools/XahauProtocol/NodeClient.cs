using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XahauProtocolTool;

/// <summary>The few JSON-RPC calls the tool makes to a <c>xahaud</c> node.</summary>
internal sealed class NodeClient
{
    /// <summary>The index of the <c>Amendments</c> ledger object: SHA-512Half of its space key, <c>f</c>.</summary>
    private const string AmendmentsIndex = "7DB0788C020F02780A673DC74757F23823FA3014C1866E72CC4CD8B226CD6EF4";

    private readonly HttpClient _http;
    private readonly Uri _url;

    internal NodeClient(HttpClient http, Uri url)
    {
        _http = http;
        _url = url;
    }

    internal async Task<string> BuildVersionAsync(CancellationToken cancellationToken)
    {
        JsonObject result = await CallAsync("server_info", new JsonObject(), cancellationToken);
        return result["info"]?["build_version"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The answer to server_info has no build_version, so the release of the node is unknown.");
    }

    internal Task<JsonObject> DefinitionsAsync(CancellationToken cancellationToken)
        => CallAsync("server_definitions", new JsonObject(), cancellationToken);

    /// <summary>The amendments the last validated ledger lists, and its index.</summary>
    internal async Task<(IReadOnlyList<string> Ids, uint LedgerIndex)> AmendmentsAsync(CancellationToken cancellationToken)
    {
        JsonObject result = await CallAsync(
            "ledger_entry",
            new JsonObject { ["index"] = AmendmentsIndex, ["ledger_index"] = "validated" },
            cancellationToken);
        return (
            result["node"]!["Amendments"]!.AsArray().Select(id => id!.GetValue<string>()).ToList(),
            result["ledger_index"]!.GetValue<uint>());
    }

    private async Task<JsonObject> CallAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        JsonObject request = new JsonObject { ["method"] = method, ["params"] = new JsonArray(parameters) };
        using StringContent content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.PostAsync(_url, content, cancellationToken);
        response.EnsureSuccessStatusCode();

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        JsonObject result = JsonNode.Parse(body)?["result"]?.AsObject()
            ?? throw new InvalidOperationException($"The answer to {method} has no result.");
        if (result["status"]?.GetValue<string>() != "success")
            throw new InvalidOperationException($"{method} was refused: {result["error"]?.ToJsonString() ?? "no reason given"}.");
        return result;
    }
}
