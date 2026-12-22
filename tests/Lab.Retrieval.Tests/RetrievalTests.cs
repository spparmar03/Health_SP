using System.Net;
using Xunit.Abstractions;

namespace Lab.Retrieval.Tests;

/// <summary>
/// Lab 2: compares search modes on data/retrieval_queries.json. Start the API first.
/// To see the table: dotnet test tests/Lab.Retrieval.Tests --logger "console;verbosity=detailed"
/// </summary>
[Collection("search api")] // not in parallel with other API tests, which would distort the latency
public class RetrievalTests(RetrievalEvaluation evaluation, ITestOutputHelper output) : IClassFixture<RetrievalEvaluation>
{
    // Reports only. It sets no quality target, so low scores do not fail it.
    [Fact]
    public void Report_is_printed_and_saved()
    {
        var report = evaluation.ToMarkdown();
        var folder = Directory.CreateDirectory(Path.Combine(evaluation.RepoRoot, "out")).FullName;
        File.WriteAllText(Path.Combine(folder, "retrieval-report.md"), report);
        output.WriteLine(report);
    }

    [Fact]
    public void Every_api_call_returns_200_or_501()
    {
        var failed = evaluation.Runs
            .Where(r => r.Status is not (HttpStatusCode.OK or HttpStatusCode.NotImplemented))
            .Select(r => $"mode {r.Mode} returned HTTP {(int)r.Status}")
            .ToList();
        Assert.True(failed.Count == 0, $"{string.Join("; ", failed)}. Check the API's log and /api/health.");
    }
}
