using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using XboxTrack.Models;

namespace XboxTrack.Services;

public class GistPersistenceService(HttpClient httpClient) : IPersistenceService
{
    private const string GistFileName = "xboxtrack-data.json";
    private const string GistsBaseUrl = "https://api.github.com/gists";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public async Task<(string GistId, XboxTrackUserData Data)> ConnectAndLoadAsync(
        string token,
        string? knownGistId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Token cannot be empty.", nameof(token));
        }

        if (!string.IsNullOrWhiteSpace(knownGistId))
        {
            var knownGist = await TryGetGistAsync(token, knownGistId.Trim(), ct);
            if (knownGist?.Files is not null && knownGist.Files.TryGetValue(GistFileName, out var knownFile))
            {
                var content = await ReadGistFileContentAsync(token, knownFile, ct);
                return (knownGist.Id!, DeserializeUserData(content));
            }
        }

        var existingGist = await FindExistingGistAsync(token, ct);
        if (existingGist is not null)
        {
            // Listing /gists may truncate large files; fetch full gist by ID to be sure.
            var fullGist = await GetGistAsync(token, existingGist.Id!, ct);
            var file = fullGist.Files?.GetValueOrDefault(GistFileName);
            var content = file is not null ? await ReadGistFileContentAsync(token, file, ct) : null;
            return (fullGist.Id!, DeserializeUserData(content));
        }

        var initialData = new XboxTrackUserData();
        var createdGist = await CreateGistAsync(token, initialData, ct);
        return (createdGist.Id!, initialData);
    }

    public async Task<XboxTrackUserData> LoadAsync(
        string token,
        string gistId,
        CancellationToken ct = default)
    {
        var gist = await GetGistAsync(token, gistId, ct);
        var file = gist.Files?.GetValueOrDefault(GistFileName);
        var content = file is not null ? await ReadGistFileContentAsync(token, file, ct) : null;
        return DeserializeUserData(content);
    }

    public async Task SaveAsync(
        string token,
        string gistId,
        XboxTrackUserData data,
        CancellationToken ct = default)
    {
        var payload = new GistUpdateRequest
        {
            Description = "XboxTrack User Data",
            Files = new Dictionary<string, GistFileContent>
            {
                [GistFileName] = new()
                {
                    Content = JsonSerializer.Serialize(data, JsonOptions)
                }
            }
        };

        using var request = CreateRequest(HttpMethod.Patch, $"{GistsBaseUrl}/{gistId}", token);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            Encoding.UTF8,
            "application/json");

        using var response = await httpClient.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
    }

    private async Task<GistResponse?> TryGetGistAsync(string token, string gistId, CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{GistsBaseUrl}/{gistId}", token);
        using var response = await httpClient.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<GistResponse>(JsonOptions, ct);
    }

    private async Task<GistResponse> GetGistAsync(string token, string gistId, CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{GistsBaseUrl}/{gistId}", token);
        using var response = await httpClient.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);

        return await response.Content.ReadFromJsonAsync<GistResponse>(JsonOptions, ct)
               ?? throw new InvalidOperationException("Failed to deserialize GitHub Gist response.");
    }

    private async Task<GistResponse?> FindExistingGistAsync(string token, CancellationToken ct)
    {
        for (var page = 1; page <= 5; page++)
        {
            using var request = CreateRequest(HttpMethod.Get, $"{GistsBaseUrl}?per_page=100&page={page}", token);
            using var response = await httpClient.SendAsync(request, ct);
            await EnsureSuccessAsync(response, ct);

            var gists = await response.Content.ReadFromJsonAsync<List<GistResponse>>(JsonOptions, ct);
            if (gists is null || gists.Count == 0)
            {
                break;
            }

            var match = gists.FirstOrDefault(g => g.Files is not null && g.Files.ContainsKey(GistFileName));
            if (match is not null)
            {
                return match;
            }

            if (gists.Count < 100)
            {
                break;
            }
        }

        return null;
    }

    private async Task<GistResponse> CreateGistAsync(string token, XboxTrackUserData data, CancellationToken ct)
    {
        var payload = new GistCreateRequest
        {
            Description = "XboxTrack User Data",
            Public = false,
            Files = new Dictionary<string, GistFileContent>
            {
                [GistFileName] = new()
                {
                    Content = JsonSerializer.Serialize(data, JsonOptions)
                }
            }
        };

        using var request = CreateRequest(HttpMethod.Post, GistsBaseUrl, token);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            Encoding.UTF8,
            "application/json");

        using var response = await httpClient.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);

        return await response.Content.ReadFromJsonAsync<GistResponse>(JsonOptions, ct)
               ?? throw new InvalidOperationException("Failed to create GitHub Gist.");
    }

    private async Task<string?> ReadGistFileContentAsync(string token, GistFileResponse file, CancellationToken ct)
    {
        if (!file.Truncated && !string.IsNullOrEmpty(file.Content))
        {
            return file.Content;
        }

        if (string.IsNullOrWhiteSpace(file.RawUrl))
        {
            return file.Content;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, file.RawUrl);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        using var response = await httpClient.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        if (method == HttpMethod.Get)
        {
            request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errorBody = await response.Content.ReadAsStringAsync(ct);
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Invalid or expired GitHub token.",
            HttpStatusCode.Forbidden => "Insufficient token permissions (make sure 'Gists: Read and write' is enabled).",
            _ => $"GitHub API error ({(int)response.StatusCode}): {errorBody}"
        };

        throw new HttpRequestException(message, null, response.StatusCode);
    }

    private static XboxTrackUserData DeserializeUserData(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return new XboxTrackUserData();
        }

        try
        {
            var data = JsonSerializer.Deserialize<XboxTrackUserData>(content, JsonOptions) ?? new XboxTrackUserData();
            var normalizedItems = new Dictionary<string, ItemMetadata>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in data.Items)
            {
                normalizedItems[kvp.Key] = kvp.Value;
            }
            data.Items = normalizedItems;
            return data;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error deserializing Gist data: {ex}");
            return new XboxTrackUserData();
        }
    }

    private sealed class GistResponse
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("files")]
        public Dictionary<string, GistFileResponse>? Files { get; set; }
    }

    private sealed class GistFileResponse
    {
        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("truncated")]
        public bool Truncated { get; set; }

        [JsonPropertyName("raw_url")]
        public string? RawUrl { get; set; }
    }

    private sealed class GistCreateRequest
    {
        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("public")]
        public bool Public { get; set; }

        [JsonPropertyName("files")]
        public Dictionary<string, GistFileContent> Files { get; set; } = new();
    }

    private sealed class GistUpdateRequest
    {
        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("files")]
        public Dictionary<string, GistFileContent> Files { get; set; } = new();
    }

    private sealed class GistFileContent
    {
        [JsonPropertyName("content")]
        public string Content { get; set; } = string.Empty;
    }
}
