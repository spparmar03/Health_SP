// Ingest (Lab 1): embed every row of data/icd10_sample.csv and upsert it into icd10_codes (pgvector).
// Signs in with `az login` (DefaultAzureCredential). No keys. Never prints tokens or full settings.
// Safe to re-run: the table and index are created only if missing, and rows are upserted by code.
using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualBasic.FileIO;
using Npgsql;
using OpenAI.Embeddings;
using Pgvector;

const int BatchSize = 16;
const int MaxRetries = 5;

if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json")))
{
    Console.WriteLine("appsettings.Local.json not found. Create it in tools/Ingest (or tools/CheckEnv) "
        + "from appsettings.Local.example.json, then rebuild.");
    return 1;
}

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.Local.json", optional: false)
    .Build();

string Setting(string key) => string.IsNullOrWhiteSpace(config[key]) || config[key]!.Contains('<')
    ? throw new InvalidOperationException($"setting '{key}' is missing or still a placeholder")
    : config[key]!;

var rows = ReadCodes(Path.Combine(AppContext.BaseDirectory, "data", "icd10_sample.csv"));
Console.WriteLine($"Read {rows.Count} codes from icd10_sample.csv");

// Skip IDE sign-ins (Visual Studio / VS Code): they may hold a different account than `az login`.
var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
{
    ExcludeVisualStudioCredential = true,
    ExcludeVisualStudioCodeCredential = true,
});

// SDK retries are off so that EmbedAsync below is the only retry loop (exactly MaxRetries).
var embeddings = new AzureOpenAIClient(new Uri(Setting("AzureOpenAI:Endpoint")), credential,
        new AzureOpenAIClientOptions { RetryPolicy = new ClientRetryPolicy(maxRetries: 0) })
    .GetEmbeddingClient(Setting("AzureOpenAI:EmbeddingDeployment"));

var connection = new NpgsqlConnectionStringBuilder
{
    Host = Setting("Postgres:Host"),
    Database = Setting("Postgres:Database"),
    Username = Setting("Postgres:User"),
    SslMode = SslMode.Require,
    MaxPoolSize = 5,
};
var dataSourceBuilder = new NpgsqlDataSourceBuilder(connection.ConnectionString);
dataSourceBuilder.UseVector();
// The password is a short-lived Entra access token, refreshed before it expires.
dataSourceBuilder.UsePeriodicPasswordProvider(
    async (_, ct) => (await credential.GetTokenAsync(
        new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]), ct)).Token,
    successRefreshInterval: TimeSpan.FromMinutes(30),
    failureRefreshInterval: TimeSpan.FromSeconds(10));
await using var db = dataSourceBuilder.Build();

// No schema in the SQL: the login's default schema is used.
await using (var create = db.CreateCommand("""
    CREATE TABLE IF NOT EXISTS icd10_codes (
        code text PRIMARY KEY,
        description text NOT NULL,
        embedding vector(1536)
    )
    """))
    await create.ExecuteNonQueryAsync();
Console.WriteLine("Table icd10_codes is ready");

var done = 0;
foreach (var batch in rows.Chunk(BatchSize))
{
    var vectors = await EmbedAsync(batch.Select(r => $"{r.Code}: {r.Description}").ToArray());
    await UpsertAsync(batch, vectors);
    done += batch.Length;
    Console.WriteLine($"Embedded and saved {done}/{rows.Count}");
}

await using (var index = db.CreateCommand("""
    CREATE INDEX IF NOT EXISTS icd10_codes_embedding_hnsw
    ON icd10_codes USING hnsw (embedding vector_cosine_ops)
    """))
    await index.ExecuteNonQueryAsync();
Console.WriteLine("HNSW index is ready");

await using var count = db.CreateCommand("SELECT count(*) FROM icd10_codes");
Console.WriteLine($"Done. icd10_codes has {await count.ExecuteScalarAsync()} rows");
return 0;

// One request per batch. On HTTP 429, waits (Retry-After if sent, otherwise 2, 4, 8, 16, 32 s) and retries.
async Task<float[][]> EmbedAsync(string[] texts)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            OpenAIEmbeddingCollection result = await embeddings.GenerateEmbeddingsAsync(texts);
            // Sort by Index so the vectors match the input order.
            return result.OrderBy(e => e.Index).Select(e => e.ToFloats().ToArray()).ToArray();
        }
        catch (ClientResultException e) when (e.Status == 429 && attempt <= MaxRetries)
        {
            var wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
            if (e.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var header) == true
                && int.TryParse(header, out var seconds) && seconds > 0)
                wait = TimeSpan.FromSeconds(seconds);
            Console.WriteLine($"Rate limited (429). Retry {attempt}/{MaxRetries} in {wait.TotalSeconds:0} s");
            await Task.Delay(wait);
        }
    }
}

// One round trip per batch. Npgsql runs the commands of a batch in a single implicit transaction.
async Task UpsertAsync((string Code, string Description)[] codes, float[][] vectors)
{
    await using var batch = db.CreateBatch();
    for (var i = 0; i < codes.Length; i++)
    {
        var command = new NpgsqlBatchCommand("""
            INSERT INTO icd10_codes (code, description, embedding) VALUES ($1, $2, $3)
            ON CONFLICT (code) DO UPDATE
            SET description = EXCLUDED.description, embedding = EXCLUDED.embedding
            """);
        command.Parameters.AddWithValue(codes[i].Code);
        command.Parameters.AddWithValue(codes[i].Description);
        command.Parameters.AddWithValue(new Vector(vectors[i]));
        batch.BatchCommands.Add(command);
    }
    await batch.ExecuteNonQueryAsync();
}

// TextFieldParser (part of .NET) handles descriptions in quotes that contain commas.
static List<(string Code, string Description)> ReadCodes(string path)
{
    using var parser = new TextFieldParser(path) { HasFieldsEnclosedInQuotes = true };
    parser.SetDelimiters(",");
    parser.ReadFields(); // header: code,description
    var codes = new List<(string, string)>();
    while (parser.ReadFields() is { } fields)
        codes.Add((fields[0], fields[1]));
    return codes;
}
