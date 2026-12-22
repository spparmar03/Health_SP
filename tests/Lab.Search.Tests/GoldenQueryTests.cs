using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace Lab.Search.Tests;

/// <summary>
/// Lab 1 evaluation: runs data/golden_queries.json against the running API and measures hit@1 and hit@3.
/// Start the API first. Set SEARCH_BASE_URL to test another address (default http://localhost:5080).
/// To see the report when the test passes: dotnet test tests/Lab.Search.Tests --logger "console;verbosity=detailed"
/// </summary>
public class GoldenQueryTests(ITestOutputHelper output)
{
    private const int K = 3;
    private const double MinHitAt3 = 0.80;

    private sealed record GoldenQuery(string Query, string[] Expected);

    [Fact]
    public async Task Golden_queries_reach_the_hit_at_3_target()
    {
        var queries = ReadGoldenQueries();

        int hit1 = 0, hit3 = 0;
        var misses = new StringBuilder();
        foreach (var golden in queries)
        {
            // An API error stops the test: counting it as a miss would make a broken API look like poor search quality.
            var results = await SearchApi.SearchAsync(golden.Query, K);
            if (results.Take(1).Any(r => golden.Expected.Contains(r.Code))) hit1++;
            if (results.Take(K).Any(r => golden.Expected.Contains(r.Code)))
            {
                hit3++;
                continue;
            }
            misses.AppendLine($"  MISS \"{golden.Query}\" expected {string.Join(" or ", golden.Expected)}, returned:");
            if (results.Length == 0) misses.AppendLine("       (nothing)");
            foreach (var r in results)
                misses.AppendLine($"       {r.Code} {r.Description} ({r.Score:0.00})");
        }

        var hitAt3 = (double)hit3 / queries.Length;
        var report = $"hit@1: {(double)hit1 / queries.Length:0.00} ({hit1}/{queries.Length})\n"
            + $"hit@3: {hitAt3:0.00} ({hit3}/{queries.Length})\n"
            + (misses.Length == 0 ? $"No misses at k={K}" : $"Misses at k={K}:\n{misses}");
        output.WriteLine(report);

        Assert.True(hitAt3 >= MinHitAt3, $"hit@3 is below the {MinHitAt3:0.00} target.\n{report}");
    }

    // Walks up from the test's output folder until it finds data/golden_queries.json.
    private static GoldenQuery[] ReadGoldenQueries()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "data", "golden_queries.json");
            if (!File.Exists(path)) continue;
            var queries = JsonSerializer.Deserialize<GoldenQuery[]>(
                File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return queries is { Length: > 0 } ? queries : throw new InvalidOperationException("golden_queries.json is empty");
        }
        throw new FileNotFoundException("data/golden_queries.json not found in any parent folder of the test");
    }
}
