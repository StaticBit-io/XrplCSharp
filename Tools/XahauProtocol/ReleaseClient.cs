using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XahauProtocolTool;

/// <summary>What the tool reads from the <c>xahaud</c> repository on GitHub.</summary>
internal sealed class ReleaseClient
{
    private const string Repository = "Xahau/xahaud";

    private readonly HttpClient _http;

    internal ReleaseClient(HttpClient http) => _http = http;

    /// <summary>The commit a release tag points at.</summary>
    internal async Task<string> CommitAsync(string release, CancellationToken cancellationToken)
    {
        JsonNode target = (await ApiAsync($"git/ref/tags/{Uri.EscapeDataString(release)}", cancellationToken))["object"]!;

        // An annotated tag is an object of its own, which names the commit.
        if (target["type"]!.GetValue<string>() == "tag")
            target = (await ApiAsync($"git/tags/{target["sha"]!.GetValue<string>()}", cancellationToken))["object"]!;

        return target["sha"]!.GetValue<string>();
    }

    /// <summary>
    /// The SHA-256 of the release binary: the <c>digest</c> GitHub states for the asset, confirmed by downloading it.
    /// The file is only hashed, and removed again.
    /// </summary>
    internal async Task<string> BinarySha256Async(string release, CancellationToken cancellationToken)
    {
        JsonNode answer = await ApiAsync($"releases/tags/{Uri.EscapeDataString(release)}", cancellationToken);
        JsonNode asset = answer["assets"]!.AsArray().SingleOrDefault(a => a!["name"]!.GetValue<string>() == release)
            ?? throw new InvalidOperationException($"The release {release} has no asset of that name.");

        const string prefix = "sha256:";
        string? digest = asset["digest"]?.GetValue<string>();
        if (digest is null || !digest.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"GitHub states no SHA-256 for the asset of {release}.");
        string stated = digest[prefix.Length..];

        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(
                asset["browser_download_url"]!.GetValue<string>(), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using FileStream stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite);
            await response.Content.CopyToAsync(stream, cancellationToken);
            stream.Position = 0;
            string actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
            if (actual != stated)
                throw new InvalidOperationException($"The binary hashes to {actual}, GitHub states {stated}.");
            return actual;
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The list of amendments in the source at a commit.</summary>
    internal Task<string> FeaturesMacroAsync(string commit, CancellationToken cancellationToken)
        => _http.GetStringAsync(
            $"https://raw.githubusercontent.com/{Repository}/{commit}/include/xrpl/protocol/detail/features.macro",
            cancellationToken);

    private async Task<JsonNode> ApiAsync(string path, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/{path}");

        // Without a token GitHub allows few calls an hour, which a shared CI runner can have used up.
        string? token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))
            ?? throw new InvalidOperationException($"GitHub answered {path} with nothing.");
    }
}
