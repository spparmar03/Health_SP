using Azure.AI.OpenAI;
using Azure.Core;
using Npgsql;
using Pgvector;

namespace Lab.Api;

/// <summary>One search hit. Score is cosine similarity (1 = same direction).</summary>
public sealed record SearchResult(string Code, string Description, double Score);

/// <summary>Lab 1: GET /api/search, semantic search over icd10_codes (pgvector).</summary>
public static class SearchEndpoint
{
    private const int MaxQueryLength = 300;
    private const int MaxResults = 20;

    // @q and @k are parameters. No schema: the login's default schema is used.
    private const string Sql = """
        SELECT code, description, 1 - (embedding <=> @q) AS score FROM icd10_codes
        ORDER BY embedding <=> @q LIMIT @k
        """;

    /// <summary>Registers the Azure OpenAI client and the Postgres data source, once each. Needs a TokenCredential in DI.</summary>
    public static IServiceCollection AddSearch(this IServiceCollection services)
    {
        services.AddSingleton(sp => new AzureOpenAIClient(
            new Uri(Setting(sp.GetRequiredService<IConfiguration>(), "AzureOpenAI:Endpoint")),
            sp.GetRequiredService<TokenCredential>()));

        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var credential = sp.GetRequiredService<TokenCredential>();
            var connection = new NpgsqlConnectionStringBuilder
            {
                Host = Setting(config, "Postgres:Host"),
                Database = Setting(config, "Postgres:Database"),
                Username = Setting(config, "Postgres:User"),
                SslMode = SslMode.Require,
                MaxPoolSize = 5,
            };
            var builder = new NpgsqlDataSourceBuilder(connection.ConnectionString);
            builder.UseVector();
            // The password is a short-lived Entra access token, refreshed before it expires.
            builder.UsePeriodicPasswordProvider(
                async (_, ct) => (await credential.GetTokenAsync(
                    new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]), ct)).Token,
                successRefreshInterval: TimeSpan.FromMinutes(30),
                failureRefreshInterval: TimeSpan.FromSeconds(10));
            return builder.Build();
        });
        return services;
    }

    public static void MapSearch(this IEndpointRouteBuilder app) => app.MapGet("/api/search", SearchAsync);

    private static async Task<IResult> SearchAsync(
        IConfiguration config, AzureOpenAIClient openAI, NpgsqlDataSource db, ILoggerFactory loggers,
        CancellationToken ct, string? q = null, int k = 5)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > MaxQueryLength)
            return Results.BadRequest(new { error = $"q is required and must be at most {MaxQueryLength} characters" });
        if (k is < 1 or > MaxResults)
            return Results.BadRequest(new { error = $"k must be from 1 to {MaxResults}" });

        var embedding = await openAI.GetEmbeddingClient(Setting(config, "AzureOpenAI:EmbeddingDeployment"))
            .GenerateEmbeddingAsync(q, cancellationToken: ct);

        await using var command = db.CreateCommand(Sql);
        command.Parameters.AddWithValue("q", new Vector(embedding.Value.ToFloats()));
        command.Parameters.AddWithValue("k", k);

        var results = new List<SearchResult>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                results.Add(new SearchResult(reader.GetString(0), reader.GetString(1), reader.GetDouble(2)));

        // Never log the query itself: it may contain patient-like text.
        loggers.CreateLogger("Lab.Api.Search").LogInformation(
            "Search: query length {QueryLength}, {ResultCount} results", q.Length, results.Count);
        return Results.Ok(results);
    }

    private static string Setting(IConfiguration config, string key)
    {
        var value = config[key];
        return string.IsNullOrWhiteSpace(value) || value.Contains('<')
            ? throw new InvalidOperationException($"setting '{key}' is missing or still a placeholder")
            : value;
    }
}
