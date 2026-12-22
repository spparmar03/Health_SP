// EmbedDemo (Lab 1): embed 5 phrases in one request and print their pairwise cosine similarity.
// Signs in with `az login` (DefaultAzureCredential). No keys. Never prints tokens.
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

string[] phrases = ["high blood pressure", "hypertension", "low blood pressure", "broken leg", "fractured femur"];

if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json")))
{
    Console.WriteLine("appsettings.Local.json not found. Create it in tools/EmbedDemo (or tools/CheckEnv) "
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

// Skip IDE sign-ins (Visual Studio / VS Code): they may hold a different account than `az login`.
var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
{
    ExcludeVisualStudioCredential = true,
    ExcludeVisualStudioCodeCredential = true,
});

var client = new AzureOpenAIClient(new Uri(Setting("AzureOpenAI:Endpoint")), credential)
    .GetEmbeddingClient(Setting("AzureOpenAI:EmbeddingDeployment"));

// One request for all phrases. Results come back with an Index, so sort by it to match the input order.
var response = await client.GenerateEmbeddingsAsync(phrases);
var vectors = response.Value.OrderBy(e => e.Index).Select(e => e.ToFloats().ToArray()).ToArray();

Console.WriteLine($"Vector length: {vectors[0].Length}");
Console.WriteLine();

// Cosine similarity table: rows and columns in the same order as the phrases.
var width = phrases.Max(p => p.Length) + 6; // room for "[n] " prefix plus spacing
const int col = 8;
Console.Write(new string(' ', width));
for (var j = 0; j < phrases.Length; j++) Console.Write($"{"[" + (j + 1) + "]",col}");
Console.WriteLine();

for (var i = 0; i < phrases.Length; i++)
{
    Console.Write($"[{i + 1}] {phrases[i]}".PadRight(width));
    for (var j = 0; j < phrases.Length; j++)
        Console.Write($"{Cosine(vectors[i], vectors[j]).ToString("0.00"),col}");
    Console.WriteLine();
}
return 0;

static double Cosine(float[] a, float[] b)
{
    double dot = 0, na = 0, nb = 0;
    for (var k = 0; k < a.Length; k++)
    {
        dot += a[k] * b[k];
        na += a[k] * a[k];
        nb += b[k] * b[k];
    }
    return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
}
