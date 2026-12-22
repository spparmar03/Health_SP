// SearchIndexer (Lab 2): create or update the team's Azure AI Search index and load data/icd10_sample.csv into it.
// Signs in with `az login` (DefaultAzureCredential). No keys. Never prints tokens or settings.
// Safe to re-run, and to run at the same time as a teammate: nothing is deleted, the index definition is always
// the same, and documents are merged by key.
using System.ClientModel;
using System.ClientModel.Primitives;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualBasic.FileIO;
using OpenAI.Embeddings;

const int BatchSize = 16;
const int MaxRetries = 5;
const string VectorProfile = "hnsw-cosine";

if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json")))
{
    Console.WriteLine("appsettings.Local.json not found. Create it in tools/SearchIndexer (or tools/CheckEnv) "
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

var indexName = Setting("Search:IndexPrefix") + "-icd10";
var indexes = new SearchIndexClient(new Uri(Setting("Search:Endpoint")), credential);
await CreateOrUpdateIndexAsync();
Console.WriteLine("Index is ready");

var documents = indexes.GetSearchClient(indexName);
var done = 0;
foreach (var batch in rows.Chunk(BatchSize))
{
    var vectors = await EmbedAsync(batch.Select(r => $"{r.Code}: {r.Description}").ToArray());
    var upload = batch.Select((row, i) => new SearchDocument
    {
        ["id"] = ToKey(row.Code),
        ["code"] = row.Code,
        ["description"] = row.Description,
        ["embedding"] = vectors[i],
    });
    await documents.IndexDocumentsAsync(IndexDocumentsBatch.MergeOrUpload(upload),
        new IndexDocumentsOptions { ThrowOnAnyError = true });
    done += batch.Length;
    Console.WriteLine($"Embedded and uploaded {done}/{rows.Count}");
}

// New documents take a moment to be counted, so check for up to 15 seconds.
var count = (await documents.GetDocumentCountAsync()).Value;
for (var i = 0; i < 15 && count < rows.Count; i++)
{
    await Task.Delay(TimeSpan.FromSeconds(1));
    count = (await documents.GetDocumentCountAsync()).Value;
}
Console.WriteLine($"Done. The index has {count} documents");
return 0;

// Azure AI Search keys allow only letters, digits, '-', '_' and '=', so E11.9 is stored under the key E11-9.
// ICD-10 codes never contain '-', so two codes cannot end up with the same key.
static string ToKey(string code) => code.Replace('.', '-');

async Task CreateOrUpdateIndexAsync()
{
    var index = new SearchIndex(indexName)
    {
        Fields =
        {
            new SimpleField("id", SearchFieldDataType.String) { IsKey = true },
            // Searchable because a semantic title field must be, and so that keyword search can find a code.
            new SearchableField("code") { IsFilterable = true, IsSortable = true },
            new SearchableField("description") { AnalyzerName = LexicalAnalyzerName.EnMicrosoft },
            new VectorSearchField("embedding", 1536, VectorProfile),
        },
        VectorSearch = new VectorSearch
        {
            Algorithms =
            {
                new HnswAlgorithmConfiguration("hnsw")
                {
                    Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine },
                },
            },
            Profiles = { new VectorSearchProfile(VectorProfile, "hnsw") },
        },
        SemanticSearch = new SemanticSearch
        {
            Configurations =
            {
                new SemanticConfiguration("default", new SemanticPrioritizedFields
                {
                    TitleField = new SemanticField("code"),
                    ContentFields = { new SemanticField("description") },
                }),
            },
        },
    };

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await indexes.CreateOrUpdateIndexAsync(index);
            return;
        }
        catch (RequestFailedException e) when (e.Status is 409 or 412 && attempt <= MaxRetries)
        {
            // A teammate is creating or updating the same index right now. Their definition is the same, so try again.
            Console.WriteLine($"Index is being changed by someone else. Retry {attempt}/{MaxRetries}");
            await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
        }
    }
}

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
