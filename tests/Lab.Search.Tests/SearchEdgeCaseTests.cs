using System.Net;
using Xunit.Abstractions;

namespace Lab.Search.Tests;

/// <summary>Lab 1 edge cases for /api/search. Start the API first (see GoldenQueryTests).</summary>
public class SearchEdgeCaseTests(ITestOutputHelper output)
{
    [Fact]
    public Task Empty_query_is_rejected() => AssertBadRequest("", k: 5);

    [Fact]
    public Task Query_longer_than_300_characters_is_rejected() => AssertBadRequest(new string('a', 301), k: 5);

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public Task K_outside_1_to_20_is_rejected(int k) => AssertBadRequest("fever", k);

    // The query is sent to Postgres as a parameter, so quotes and SQL are only text to embed, never run.
    [Theory]
    [InlineData("' ; --")]
    [InlineData("fever'; DROP TABLE icd10_codes; --")]
    [InlineData("\"chest pain\" OR 1=1")]
    public async Task Quotes_and_sql_characters_are_treated_as_text(string query) =>
        Assert.NotEmpty(await SearchApi.SearchAsync(query, k: 3));

    // Why nonsense still returns results: vector search has no idea of "no match". The model turns ANY text
    // into a vector, every stored code is some distance from it, and ORDER BY distance LIMIT k returns the
    // k nearest rows however far away they are. (Keyword search differs: no shared words means no rows.)
    // Only the score hints that a match is poor, so an app that must say "no match" needs a minimum score,
    // chosen by comparing the scores of real and nonsense queries.
    [Fact]
    public async Task Nonsense_query_still_returns_the_nearest_codes()
    {
        var results = await SearchApi.SearchAsync("zzzzqqq", k: 3);

        Assert.Equal(3, results.Length);
        output.WriteLine($"Top score for \"zzzzqqq\": {results[0].Score:0.00} ({results[0].Code} {results[0].Description})");
    }

    private static async Task AssertBadRequest(string query, int k)
    {
        using var response = await SearchApi.GetAsync(query, k);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
