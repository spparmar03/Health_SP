using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Lab.Retrieval.Tests;

public sealed record RetrievalQuery(string Id, string Category, string Query, string[] Expected);
public sealed record SearchResult(string Code, string Description, double Score);

/// <summary>One measured query. Rank is the position of the first expected code (1 = first), or 0 if not in the top 5.</summary>
public sealed record Measurement(RetrievalQuery Query, SearchResult[] Results, int Rank, double Milliseconds);

/// <summary>The outcome for one mode. A mode that returned an error has no measurements, so its scores are never partial.</summary>
public sealed record ModeRun(string Mode, HttpStatusCode Status, IReadOnlyList<Measurement> Measurements);

/// <summary>
/// Runs data/retrieval_queries.json through /api/search once per mode, and shares the outcome with all tests in the class.
/// SEARCH_MODES: comma separated, default "vector". SEARCH_BASE_URL: default http://localhost:5080.
/// </summary>
public sealed class RetrievalEvaluation : IAsyncLifetime
{
    private const int K = 5;

    public List<ModeRun> Runs { get; } = [];
    public string RepoRoot { get; } = FindRepoRoot();

    public async Task InitializeAsync()
    {
        var baseUrl = BaseUrl;
        var modes = Env("SEARCH_MODES", "vector")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct();
        var queries = ReadData<RetrievalQuery[]>("retrieval_queries.json");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        foreach (var mode in modes)
            Runs.Add(await RunModeAsync(http, baseUrl, mode, queries));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    internal static string BaseUrl => Env("SEARCH_BASE_URL", "http://localhost:5080").TrimEnd('/');

    internal static T ReadData<T>(string fileName) => JsonSerializer.Deserialize<T>(
        File.ReadAllText(Path.Combine(FindRepoRoot(), "data", fileName)),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static async Task<ModeRun> RunModeAsync(HttpClient http, string baseUrl, string mode, RetrievalQuery[] queries)
    {
        // Untimed first call: it pays for sign-in and new connections, which would distort the average latency.
        var (status, _, _) = await SearchAsync(http, baseUrl, mode, "warm up");
        if (status != HttpStatusCode.OK) return new ModeRun(mode, status, []);

        var measurements = new List<Measurement>();
        foreach (var query in queries)
        {
            (status, var results, var ms) = await SearchAsync(http, baseUrl, mode, query.Query);
            // Stop at the first error: counting errors as misses would make a broken API look like poor search quality.
            if (status != HttpStatusCode.OK) return new ModeRun(mode, status, []);
            measurements.Add(new Measurement(
                query, results, Array.FindIndex(results, r => query.Expected.Contains(r.Code)) + 1, ms));
        }
        return new ModeRun(mode, status, measurements);
    }

    internal static async Task<(HttpStatusCode Status, SearchResult[] Results, double Milliseconds)> SearchAsync(
        HttpClient http, string baseUrl, string mode, string q)
    {
        try
        {
            var timer = Stopwatch.StartNew();
            using var response = await http.GetAsync(
                $"{baseUrl}/api/search?q={Uri.EscapeDataString(q)}&k={K}&mode={Uri.EscapeDataString(mode)}");
            var results = response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<SearchResult[]>() ?? []
                : [];
            return (response.StatusCode, results, timer.Elapsed.TotalMilliseconds);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                "Could not reach the search API. Start it with `dotnet run --project src/Lab.Api`, or check SEARCH_BASE_URL.", e);
        }
    }

    /// <summary>The report as Markdown. Columns are padded so it also reads well in a terminal.</summary>
    public string ToMarkdown()
    {
        var text = new StringBuilder("# Retrieval report\n\n");
        text.AppendLine($"Created {DateTime.Now:yyyy-MM-dd HH:mm}. MRR counts the top {K} results.\n");
        text.AppendLine("| Mode           | Category     | Queries | hit@1 | hit@3 |  MRR | Avg ms |");
        text.AppendLine("|----------------|--------------|--------:|------:|------:|-----:|-------:|");
        foreach (var run in Runs.Where(r => r.Measurements.Count > 0))
        {
            AppendRow(text, run.Mode, "overall", run.Measurements);
            foreach (var category in run.Measurements.GroupBy(m => m.Query.Category))
                AppendRow(text, run.Mode, category.Key, category.ToList());
        }

        foreach (var run in Runs.Where(r => r.Measurements.Count == 0))
            text.AppendLine(run.Status == HttpStatusCode.NotImplemented
                ? $"\nMode `{run.Mode}` skipped: not implemented yet (HTTP 501)."
                : $"\nMode `{run.Mode}` not measured: the API returned HTTP {(int)run.Status}.");

        foreach (var run in Runs.Where(r => r.Measurements.Count > 0))
        {
            text.AppendLine($"\n## Missed at k=3: {run.Mode}\n");
            var misses = run.Measurements.Where(m => m.Rank is 0 or > 3).ToList();
            if (misses.Count == 0) text.AppendLine("None.");
            foreach (var m in misses)
            {
                var top = m.Results.Length == 0 ? "nothing" : string.Join(", ", m.Results.Take(3).Select(r => r.Code));
                text.AppendLine($"- {m.Query.Id} ({m.Query.Category}) \"{m.Query.Query}\": "
                    + $"expected {string.Join(" or ", m.Query.Expected)}, got {top}");
            }
        }
        return text.ToString().ReplaceLineEndings("\n");
    }

    private static void AppendRow(StringBuilder text, string mode, string category, IReadOnlyList<Measurement> rows) =>
        text.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| {mode,-14} | {category,-12} | {rows.Count,7} | {rows.Average(m => m.Rank == 1 ? 1.0 : 0),5:0.00} "
            + $"| {rows.Average(m => m.Rank is >= 1 and <= 3 ? 1.0 : 0),5:0.00} "
            + $"| {rows.Average(m => m.Rank == 0 ? 0 : 1.0 / m.Rank),4:0.00} | {rows.Average(m => m.Milliseconds),6:0} |"));

    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "data", "retrieval_queries.json")))
                return dir.FullName;
        throw new FileNotFoundException("data/retrieval_queries.json not found in any parent folder of the test");
    }
}
