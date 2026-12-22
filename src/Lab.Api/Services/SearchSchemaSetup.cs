using Npgsql;

namespace Lab.Api.Services;

/// <summary>
/// Adds the full-text search column and index used by mode=keyword when the API starts. Safe to run many times.
/// If it fails (database unreachable, or tools/Ingest has not created the table yet) the API still starts,
/// so /api/health keeps working. Restart the API after fixing the cause.
/// </summary>
public sealed class SearchSchemaSetup(IServiceProvider services, ILogger<SearchSchemaSetup> logger) : IHostedService
{
    private const string Sql = """
        ALTER TABLE icd10_codes ADD COLUMN IF NOT EXISTS description_tsv tsvector
          GENERATED ALWAYS AS (to_tsvector('english', code || ' ' || description)) STORED;
        CREATE INDEX IF NOT EXISTS icd10_codes_tsv_idx ON icd10_codes USING GIN (description_tsv);
        """;

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            // Resolved here, not in the constructor, so a missing setting is also reported below.
            await using var command = services.GetRequiredService<NpgsqlDataSource>().CreateCommand(Sql);
            await command.ExecuteNonQueryAsync(ct);
            logger.LogInformation("Keyword search column and index are ready");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Keyword search is not set up: {Reason}. Fix this, then restart the API.", e.Message);
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
