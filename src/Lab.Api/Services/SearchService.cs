using Azure.AI.OpenAI;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Npgsql;
using Pgvector;

namespace Lab.Api.Services;

/// <summary>One search hit. Score depends on the mode, so do not compare scores between modes.</summary>
public sealed record SearchResult(string Code, string Description, double Score);

/// <summary>
/// Searches the ICD-10 codes. One method per mode: vector, keyword and hybrid use PostgreSQL, azure-* use Azure AI Search.
/// Callers validate the input first.
/// </summary>
public sealed class SearchService(
    IConfiguration config, AzureOpenAIClient openAI, NpgsqlDataSource db, SearchClient azureSearch,
    ILogger<SearchService> logger)
{
    public const string DefaultMode = "vector";

    public static readonly IReadOnlyList<string> Modes =
        ["vector", "keyword", "hybrid", "azure-vector", "azure-hybrid", "azure-semantic"];

    // How many results hybrid takes from each search before merging, and azure-* from the vector search.
    private const int Candidates = 20;

    // @q and @k are parameters. No schema: the login's default schema is used.
    private const string VectorSql = """
        SELECT code, description, 1 - (embedding <=> @q) AS score FROM icd10_codes
        ORDER BY embedding <=> @q LIMIT @k
        """;

    // websearch_to_tsquery never fails on odd input (quotes, SQL characters). It needs every word to match,
    // except common words such as "the". An exact code match always comes first, with score 1.
    private const string KeywordSql = """
        SELECT code, description,
               CASE WHEN lower(code) = lower(trim(@q)) THEN 1::float8
                    ELSE ts_rank_cd(description_tsv, query)::float8 END AS score
        FROM icd10_codes, websearch_to_tsquery('english', @q) AS query
        WHERE description_tsv @@ query OR lower(code) = lower(trim(@q))
        ORDER BY lower(code) = lower(trim(@q)) DESC, score DESC, code
        LIMIT @k
        """;

    /// <summary>
    /// Runs the method for one of <see cref="Modes"/>, then removes results that score below minScore (null keeps all).
    /// Each mode has its own score scale, so a useful minScore for one mode is wrong for another.
    /// </summary>
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        string mode, string q, int k, double? minScore = null, CancellationToken ct = default)
    {
        var results = await (mode switch
        {
            "vector" => VectorAsync(q, k, ct),
            "keyword" => KeywordAsync(q, k, ct),
            "hybrid" => HybridAsync(q, k, ct),
            "azure-vector" => AzureVectorAsync(q, k, ct),
            "azure-hybrid" => AzureHybridAsync(q, k, ct),
            "azure-semantic" => AzureSemanticAsync(q, k, ct),
            _ => throw new ArgumentException("unknown search mode", nameof(mode)),
        });

        if (minScore is { } min)
            results = results.Where(r => r.Score >= min).ToList();

        // Never log the query itself: it may contain patient-like text.
        logger.LogInformation("Search: query length {QueryLength}, {ResultCount} results", q.Length, results.Count);
        return results;
    }

    /// <summary>Nearest codes by embedding (pgvector). Score is cosine similarity (1 = same direction).</summary>
    public async Task<IReadOnlyList<SearchResult>> VectorAsync(string q, int k, CancellationToken ct = default)
    {
        var embedding = await EmbedAsync(q, ct);

        await using var command = db.CreateCommand(VectorSql);
        command.Parameters.AddWithValue("q", new Vector(embedding));
        command.Parameters.AddWithValue("k", k);
        return await ReadResultsAsync(command, ct);
    }

    /// <summary>
    /// PostgreSQL full-text search. Score is ts_rank_cd, or 1 for an exact code match.
    /// The column it searches is added by <see cref="SearchSchemaSetup"/>.
    /// </summary>
    public async Task<IReadOnlyList<SearchResult>> KeywordAsync(string q, int k, CancellationToken ct = default)
    {
        await using var command = db.CreateCommand(KeywordSql);
        command.Parameters.AddWithValue("q", q);
        command.Parameters.AddWithValue("k", k);
        return await ReadResultsAsync(command, ct);
    }

    /// <summary>Vector and keyword search merged with Reciprocal Rank Fusion. Score is the RRF score.</summary>
    public async Task<IReadOnlyList<SearchResult>> HybridAsync(string q, int k, CancellationToken ct = default)
    {
        var searches = await Task.WhenAll(
            KeywordAsync(q, Candidates, ct),
            VectorAsync(q, Candidates, ct));

        // Keyword comes first so that it wins ties: an exact code match beats an equally ranked vector guess.
        var merged = ReciprocalRankFusion.Merge(
            searches.Select(IReadOnlyList<string> (results) => results.Select(r => r.Code).ToList()).ToArray());

        var descriptions = searches.SelectMany(results => results)
            .DistinctBy(r => r.Code).ToDictionary(r => r.Code, r => r.Description);
        return merged.Take(k).Select(m => new SearchResult(m.Code, descriptions[m.Code], m.Score)).ToList();
    }

    /// <summary>Azure AI Search: nearest codes by embedding only.</summary>
    public async Task<IReadOnlyList<SearchResult>> AzureVectorAsync(string q, int k, CancellationToken ct = default) =>
        await AzureSearchAsync(searchText: null, await AzureOptionsAsync(q, k, ct), ct);

    /// <summary>Azure AI Search: keyword and vector search, merged by Azure with RRF.</summary>
    public async Task<IReadOnlyList<SearchResult>> AzureHybridAsync(string q, int k, CancellationToken ct = default) =>
        await AzureSearchAsync(q, await AzureOptionsAsync(q, k, ct), ct);

    /// <summary>Same as azure-hybrid, then reordered by the semantic ranker. Score is the reranker score (0 to 4).</summary>
    public async Task<IReadOnlyList<SearchResult>> AzureSemanticAsync(string q, int k, CancellationToken ct = default)
    {
        var options = await AzureOptionsAsync(q, k, ct);
        options.QueryType = SearchQueryType.Semantic;
        options.SemanticSearch = new SemanticSearchOptions
        {
            SemanticConfigurationName = "default",
            // Fail rather than quietly return results that were never reranked.
            ErrorMode = SemanticErrorMode.Fail,
        };
        return await AzureSearchAsync(q, options, ct);
    }

    private async Task<SearchOptions> AzureOptionsAsync(string q, int k, CancellationToken ct) => new()
    {
        Size = k,
        Select = { "code", "description" },
        VectorSearch = new VectorSearchOptions
        {
            Queries =
            {
                new VectorizedQuery(await EmbedAsync(q, ct)) { KNearestNeighborsCount = Candidates, Fields = { "embedding" } },
            },
        },
    };

    private async Task<IReadOnlyList<SearchResult>> AzureSearchAsync(string? searchText, SearchOptions options, CancellationToken ct)
    {
        SearchResults<SearchDocument> response = await azureSearch.SearchAsync<SearchDocument>(searchText, options, ct);
        var results = new List<SearchResult>();
        await foreach (var hit in response.GetResultsAsync().WithCancellation(ct))
            results.Add(new SearchResult(
                hit.Document.GetString("code"),
                hit.Document.GetString("description"),
                hit.SemanticSearch?.RerankerScore ?? hit.Score ?? 0));
        return results;
    }

    private async Task<ReadOnlyMemory<float>> EmbedAsync(string q, CancellationToken ct)
    {
        var embedding = await openAI.GetEmbeddingClient(config.Required("AzureOpenAI:EmbeddingDeployment"))
            .GenerateEmbeddingAsync(q, cancellationToken: ct);
        return embedding.Value.ToFloats();
    }

    // Expects the columns code, description, score.
    private static async Task<IReadOnlyList<SearchResult>> ReadResultsAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var results = new List<SearchResult>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            results.Add(new SearchResult(reader.GetString(0), reader.GetString(1), reader.GetDouble(2)));
        return results;
    }
}
