using System.Net.Http.Json;

namespace Lab.Search.Tests;

public sealed record SearchResult(string Code, string Description, double Score);

/// <summary>Calls /api/search on the running API. Address: SEARCH_BASE_URL, default http://localhost:5080.</summary>
internal static class SearchApi
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly string BaseUrl =
        (Environment.GetEnvironmentVariable("SEARCH_BASE_URL") is { } url && !string.IsNullOrWhiteSpace(url)
            ? url : "http://localhost:5080").TrimEnd('/');

    public static async Task<HttpResponseMessage> GetAsync(string query, int k)
    {
        try
        {
            return await Http.GetAsync($"{BaseUrl}/api/search?q={Uri.EscapeDataString(query)}&k={k}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                "Could not reach the search API. Start it with `dotnet run --project src/Lab.Api`, or check SEARCH_BASE_URL.", e);
        }
    }

    /// <summary>Runs a search that must succeed. Any status other than 2xx fails the test.</summary>
    public static async Task<SearchResult[]> SearchAsync(string query, int k)
    {
        using var response = await GetAsync(query, k);
        // Status only: in Development the error body can contain request headers and stack traces.
        Assert.True(response.IsSuccessStatusCode,
            $"The search API returned HTTP {(int)response.StatusCode} for \"{query}\". Check the API's log. "
            + "If it is a database error, check /api/health and that tools/Ingest has run.");
        return await response.Content.ReadFromJsonAsync<SearchResult[]>() ?? [];
    }
}
