using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OpenAI.Chat;

namespace Lab.Health;

/// <summary>Result of one environment check. Detail never contains secrets or tokens.</summary>
public sealed record CheckResult(string Name, bool Ok, string Detail);

/// <summary>
/// The four Lab 0 smoke checks (chat, embeddings, postgres, search), shared by
/// tools/CheckEnv and the /api/health endpoint. Signs in with Entra (no keys).
/// </summary>
public sealed class EnvironmentChecks(IConfiguration config, TokenCredential credential)
{
    /// <summary>
    /// DefaultAzureCredential without IDE sign-ins (Visual Studio / VS Code), which may hold a
    /// different (corporate) account and are tried before Azure CLI. The lab signs in with `az login`.
    /// </summary>
    public static TokenCredential CreateCredential() => new DefaultAzureCredential(new DefaultAzureCredentialOptions
    {
        ExcludeVisualStudioCredential = true,
        ExcludeVisualStudioCodeCredential = true,
    });

    /// <summary>Runs all checks in order. Never throws: each failure becomes a result with Ok = false.</summary>
    public async Task<IReadOnlyList<CheckResult>> RunAllAsync(CancellationToken ct = default) =>
    [
        await ChatAsync(ct),
        await EmbeddingsAsync(ct),
        await PostgresAsync(ct),
        await SearchAsync(ct),
    ];

    // One public method per service, so callers (e.g. tests) can run a single check. None of them throw.
    public Task<CheckResult> ChatAsync(CancellationToken ct = default) => RunAsync("chat", CheckChatAsync, ct);
    public Task<CheckResult> EmbeddingsAsync(CancellationToken ct = default) => RunAsync("embeddings", CheckEmbeddingsAsync, ct);
    public Task<CheckResult> PostgresAsync(CancellationToken ct = default) => RunAsync("postgres", CheckPostgresAsync, ct);
    public Task<CheckResult> SearchAsync(CancellationToken ct = default) => RunAsync("search", CheckSearchAsync, ct);

    private static async Task<CheckResult> RunAsync(
        string name, Func<CancellationToken, Task<(bool Ok, string Detail)>> check, CancellationToken ct)
    {
        try
        {
            var (ok, detail) = await check(ct);
            return new CheckResult(name, ok, detail);
        }
        catch (Exception e)
        {
            return new CheckResult(name, false, Short(e));
        }
    }

    private async Task<(bool, string)> CheckChatAsync(CancellationToken ct)
    {
        ChatClient chat = OpenAIClient().GetChatClient(Setting("AzureOpenAI:ChatDeployment"));
        ChatCompletion r = await chat.CompleteChatAsync(
            [new UserChatMessage("Reply with one word: ready")], cancellationToken: ct);
        var reply = r.Content.Count > 0 ? r.Content[0].Text.Trim() : "";
        return reply.Length > 0 ? (true, reply[..Math.Min(20, reply.Length)]) : (false, "empty reply");
    }

    private async Task<(bool, string)> CheckEmbeddingsAsync(CancellationToken ct)
    {
        var emb = OpenAIClient().GetEmbeddingClient(Setting("AzureOpenAI:EmbeddingDeployment"));
        var e = await emb.GenerateEmbeddingAsync("chest pain", cancellationToken: ct);
        var length = e.Value.ToFloats().Length;
        return (length > 0, $"vector length {length}");
    }

    private async Task<(bool, string)> CheckPostgresAsync(CancellationToken ct)
    {
        // Entra access token as the password.
        var token = await credential.GetTokenAsync(
            new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]), ct);
        var csb = new NpgsqlConnectionStringBuilder
        {
            Host = Setting("Postgres:Host"),
            Database = Setting("Postgres:Database"),
            Username = Setting("Postgres:User"),
            Password = token.Token,
            SslMode = SslMode.Require,
            Timeout = 10,
        };
        await using var conn = new NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync(ct);

        await using (var ping = new NpgsqlCommand("SELECT 1", conn))
            if (Convert.ToInt32(await ping.ExecuteScalarAsync(ct)) != 1)
                return (false, "SELECT 1 did not return 1");

        var exts = new List<string>();
        await using (var cmd = new NpgsqlCommand("SELECT extname FROM pg_extension", conn))
        await using (var rd = await cmd.ExecuteReaderAsync(ct))
            while (await rd.ReadAsync(ct)) exts.Add(rd.GetString(0));

        var hasVector = exts.Contains("vector");
        return (hasVector, hasVector ? "pgvector installed" : "vector extension missing");
    }

    private async Task<(bool, string)> CheckSearchAsync(CancellationToken ct)
    {
        // Zero indexes is still a pass: the first index is created in Lab 1.
        var idx = new SearchIndexClient(new Uri(Setting("Search:Endpoint")), credential);
        var count = 0;
        await foreach (var _ in idx.GetIndexNamesAsync(ct)) count++;
        return (true, $"{count} indexes");
    }

    private AzureOpenAIClient OpenAIClient() =>
        new(new Uri(Setting("AzureOpenAI:Endpoint")), credential);

    private string Setting(string key)
    {
        var value = config[key];
        return string.IsNullOrWhiteSpace(value) || value.Contains('<')
            ? throw new InvalidOperationException($"setting '{key}' is missing or still a placeholder")
            : value;
    }

    // First line of the error message only, capped, so nothing long or sensitive is returned.
    private static string Short(Exception e)
    {
        var line = e.Message.Split('\n')[0].Trim();
        return line.Length > 120 ? line[..120] + "..." : line;
    }
}
