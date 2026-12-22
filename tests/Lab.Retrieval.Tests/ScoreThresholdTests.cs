using System.Globalization;
using System.Net;
using Xunit.Abstractions;

namespace Lab.Retrieval.Tests;

/// <summary>
/// Lab 2: looks for a minScore that separates nonsense from real queries. Start the API first.
/// To see the result: dotnet test tests/Lab.Retrieval.Tests --filter ScoreThreshold --logger "console;verbosity=detailed"
/// </summary>
[Collection("search api")]
public class ScoreThresholdTests(ITestOutputHelper output)
{
    private const int ParallelCalls = 4; // the API has only 5 database connections

    private sealed record NonsenseQuery(string Id, string Query);

    // Reports only: "no clean threshold" is a finding, not a failure. An API error does fail the test.
    [Theory]
    [InlineData("vector")]
    [InlineData("azure-semantic")]
    public async Task Suggest_a_minimum_score(string mode)
    {
        var nonsense = RetrievalEvaluation.ReadData<NonsenseQuery[]>("nonsense_queries.json");
        var real = RetrievalEvaluation.ReadData<RetrievalQuery[]>("retrieval_queries.json");

        var nonsenseTop = await TopResultsAsync(mode, nonsense.Select(n => n.Query));
        var realTop = await TopResultsAsync(mode, real.Select(r => r.Query));
        if (nonsenseTop is null || realTop is null)
        {
            output.WriteLine($"{mode}: skipped, not implemented yet (HTTP 501)");
            return;
        }

        var worstNonsense = nonsense.Zip(nonsenseTop).Where(x => x.Second is not null).MaxBy(x => x.Second!.Score);
        var correct = real.Zip(realTop).Where(x => x.Second is not null && x.First.Expected.Contains(x.Second.Code)).ToList();
        if (worstNonsense.Second is null || correct.Count == 0)
        {
            output.WriteLine($"{mode}: cannot suggest a threshold (no nonsense results, or no real query answered correctly)");
            return;
        }

        var weakestCorrect = correct.MinBy(x => x.Second!.Score);
        double high = worstNonsense.Second.Score, low = weakestCorrect.Second!.Score;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            {mode}
              Highest top-1 score on {nonsense.Length} nonsense queries: {high:0.000} ("{worstNonsense.First.Query}")
              Lowest top-1 score on {correct.Count} correctly answered real queries (of {real.Length}): {low:0.000} ("{weakestCorrect.First.Query}")
            """));
        output.WriteLine(low > high
            ? string.Create(CultureInfo.InvariantCulture, $"  Suggested minScore: {(low + high) / 2:0.000}")
            : $"  no clean threshold ({correct.Count(x => x.Second!.Score <= high)} correct answers score no higher than the best nonsense)");
    }

    /// <summary>The first result of each query, in input order (null if it had none). Returns null if the mode is not implemented.</summary>
    private static async Task<SearchResult?[]?> TopResultsAsync(string mode, IEnumerable<string> queries)
    {
        var list = queries.ToArray();
        var top = new SearchResult?[list.Length];
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // The first call runs alone, so a mode that is broken or missing stops here.
        var status = await SearchOneAsync(0);
        if (status == HttpStatusCode.NotImplemented) return null;
        await Parallel.ForEachAsync(Enumerable.Range(1, list.Length - 1),
            new ParallelOptions { MaxDegreeOfParallelism = ParallelCalls }, async (i, _) => await SearchOneAsync(i));
        return top;

        async Task<HttpStatusCode> SearchOneAsync(int i)
        {
            var (code, results, _) = await RetrievalEvaluation.SearchAsync(http, RetrievalEvaluation.BaseUrl, mode, list[i]);
            Assert.True(code is HttpStatusCode.OK or HttpStatusCode.NotImplemented,
                $"mode {mode} returned HTTP {(int)code}. Check the API's log and /api/health.");
            top[i] = results.FirstOrDefault();
            return code;
        }
    }
}
