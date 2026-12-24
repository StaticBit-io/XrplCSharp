using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XahauVectorsTool;

/// <summary>JSON-RPC calls to a public <c>xahaud</c> node: one at a time, with a pause after each.</summary>
internal sealed class NodeClient
{
    private const int Attempts = 8;

    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly TimeSpan _pause;

    internal NodeClient(HttpClient http, Uri url, TimeSpan pause)
    {
        _http = http;
        _url = url;
        _pause = pause;
    }

    /// <summary>Calls a method of API version 2.</summary>
    /// <returns>The result, or <c>null</c> if the node has no such ledger object.</returns>
    /// <exception cref="InvalidOperationException">The node refused the call for another reason.</exception>
    internal async Task<JsonObject?> CallAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        parameters["api_version"] = 2;
        JsonObject request = new JsonObject { ["method"] = method, ["params"] = new JsonArray(parameters) };
        string body = request.ToJsonString();

        for (int attempt = 1; ; attempt++)
        {
            using StringContent content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await _http.PostAsync(_url, content, cancellationToken);
            await Task.Delay(_pause, cancellationToken);

            string? error = null;
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable)
            {
                error = $"HTTP {(int)response.StatusCode}";
            }
            else
            {
                response.EnsureSuccessStatusCode();
                string answer = await response.Content.ReadAsStringAsync(cancellationToken);
                JsonObject result = JsonNode.Parse(answer)?["result"]?.AsObject()
                    ?? throw new InvalidOperationException($"The answer to {method} has no result.");
                if (result["status"]?.GetValue<string>() == "success")
                    return result;

                error = result["error"]?.GetValue<string>();
                if (error == "entryNotFound")
                    return null;
                if (error is not ("tooBusy" or "slowDown"))
                    throw new InvalidOperationException($"{method} was refused: {error ?? "no reason given"}.");
            }

            // A public server says when it is asked too often; wait longer each time instead of giving up a long run.
            if (attempt == Attempts)
                throw new InvalidOperationException($"{method} was refused {Attempts} times: {error}.");
            await Task.Delay(TimeSpan.FromSeconds(5 * attempt), cancellationToken);
        }
    }
}
