using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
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
    private readonly TimeSpan _downloadLimit;
    private readonly TimeSpan _retryDelay;

    /// <summary>How often a file of the source is asked for before the failure is reported.</summary>
    private const int Attempts = 4;

    /// <param name="http">Its <see cref="HttpClient.Timeout"/> limits every call but the download of the binary.</param>
    /// <param name="downloadLimit">
    /// Limit of the download. The binary is large, so by default it is ten times that of a call.
    /// </param>
    /// <param name="retryDelay">Wait before the second attempt at a file of the source; it grows with each.</param>
    internal ReleaseClient(HttpClient http, TimeSpan? downloadLimit = null, TimeSpan? retryDelay = null)
    {
        _http = http;
        _downloadLimit = downloadLimit ?? http.Timeout * 10;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(2);
    }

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

        string actual = await HashOfDownloadAsync(asset["browser_download_url"]!.GetValue<string>(), cancellationToken);
        if (actual != stated)
            throw new InvalidOperationException($"The binary hashes to {actual}, GitHub states {stated}.");
        return actual;
    }

    private async Task<string> HashOfDownloadAsync(string url, CancellationToken cancellationToken)
    {
        // HttpClient.Timeout ends with the headers here, so the body would be waited for without end.
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_downloadLimit);

        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();

            await using FileStream stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite);
            await response.Content.CopyToAsync(stream, limit.Token);
            stream.Position = 0;
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, limit.Token));
        }
        catch (OperationCanceledException e) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The download of {url} took longer than {_downloadLimit}.", e);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The paths of all files of the source at a commit.</summary>
    internal async Task<IReadOnlyList<string>> TreeAsync(string commit, CancellationToken cancellationToken)
    {
        JsonNode answer = await ApiAsync($"git/trees/{commit}?recursive=1", cancellationToken);
        // A cut list would let files go unsearched.
        if (answer["truncated"]?.GetValue<bool>() != false)
            throw new InvalidOperationException($"GitHub cut the list of files of {commit}.");
        return answer["tree"]!.AsArray()
            .Where(entry => entry!["type"]!.GetValue<string>() == "blob")
            .Select(entry => entry!["path"]!.GetValue<string>())
            .ToList();
    }

    /// <summary>A file of the source at a commit.</summary>
    internal async Task<string> SourceAsync(string commit, string path, CancellationToken cancellationToken)
    {
        string url = $"https://raw.githubusercontent.com/{Repository}/{commit}/{path}";
        // Well over a hundred files are read in a row, and one passing failure is not to end the run.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await _http.GetStringAsync(url, cancellationToken);
            }
            catch (HttpRequestException e) when (attempt < Attempts
                && (e.StatusCode is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError))
            {
            }
            catch (TaskCanceledException) when (attempt < Attempts && !cancellationToken.IsCancellationRequested)
            {
                // The time limit of the client.
            }

            await Task.Delay(_retryDelay * attempt, cancellationToken);
        }
    }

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
