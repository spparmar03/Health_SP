using System.ClientModel;
using Azure;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Search.Documents;
using Lab.Api.Services;
using Npgsql;

namespace Lab.Api;

/// <summary>GET /api/search: validates the input and calls <see cref="SearchService"/>.</summary>
public static class SearchEndpoint
{
    private const int MaxQueryLength = 300;
    private const int MaxResults = 20;

    /// <summary>Registers SearchService, its Azure clients and the Postgres data source, once each. Needs a TokenCredential in DI.</summary>
    public static IServiceCollection AddSearch(this IServiceCollection services)
    {
        services.AddSingleton(sp => new AzureOpenAIClient(
            new Uri(sp.GetRequiredService<IConfiguration>().Required("AzureOpenAI:Endpoint")),
            sp.GetRequiredService<TokenCredential>()));

        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var credential = sp.GetRequiredService<TokenCredential>();
            var connection = new NpgsqlConnectionStringBuilder
            {
                Host = config.Required("Postgres:Host"),
                Database = config.Required("Postgres:Database"),
                Username = config.Required("Postgres:User"),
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

        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            return new SearchClient(
                new Uri(config.Required("Search:Endpoint")),
                config.Required("Search:IndexPrefix") + "-icd10",
                sp.GetRequiredService<TokenCredential>());
        });

        services.AddSingleton<SearchService>();
        services.AddHostedService<SearchSchemaSetup>();
        return services;
    }

    public static void MapSearch(this IEndpointRouteBuilder app) => app.MapGet("/api/search", SearchAsync);

    private static async Task<IResult> SearchAsync(
        SearchService search, ILoggerFactory loggers, CancellationToken ct, string? q = null, int k = 5, string mode = SearchService.DefaultMode,
        double? minScore = null)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > MaxQueryLength)
            return Results.BadRequest(new { error = $"q is required and must be at most {MaxQueryLength} characters" });
        if (k is < 1 or > MaxResults)
            return Results.BadRequest(new { error = $"k must be from 1 to {MaxResults}" });
        if (!SearchService.Modes.Contains(mode))
            return Results.BadRequest(new { error = $"mode must be one of: {string.Join(", ", SearchService.Modes)}" });

        try
        {
            return Results.Ok(await search.SearchAsync(mode, q, k, minScore, ct));
        }
        // RequestFailedException comes from Azure AI Search, ClientResultException from Azure OpenAI.
        catch (Exception e) when (e is RequestFailedException or ClientResultException)
        {
            // Status only: the error text can repeat parts of the query.
            var status = (e as RequestFailedException)?.Status ?? ((ClientResultException)e).Status;
            loggers.CreateLogger("Lab.Api.Search").LogError("Azure call failed with status {Status}", status);
            return Results.Json(new { error = "Azure search request failed" }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Reads a setting, or throws if it is missing or still a placeholder from the example file.</summary>
    internal static string Required(this IConfiguration config, string key)
    {
        var value = config[key];
        return string.IsNullOrWhiteSpace(value) || value.Contains('<')
            ? throw new InvalidOperationException($"setting '{key}' is missing or still a placeholder")
            : value;
    }
}
