// CheckEnv: Lab 0 smoke test. Proves chat, embeddings, Postgres and Search are reachable
// with your Entra sign-in (az login). No keys. Never prints tokens or secrets.
// The checks live in src/Lab.Health and are shared with GET /api/health.
using Lab.Health;
using Microsoft.Extensions.Configuration;

var settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
if (!File.Exists(settingsPath))
{
    Console.WriteLine("FAIL settings: appsettings.Local.json not found. Copy appsettings.Local.example.json "
        + "to appsettings.Local.json in tools/CheckEnv, fill in your values, then rebuild.");
    return 1;
}

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.Local.json", optional: false)
    .AddEnvironmentVariables()
    .Build();

var checks = new EnvironmentChecks(config, EnvironmentChecks.CreateCredential());
var results = await checks.RunAllAsync();

foreach (var r in results)
    Console.WriteLine(r.Ok
        ? $"PASS {r.Name}" + (r.Detail.Length > 0 ? $" ({r.Detail})" : "")
        : $"FAIL {r.Name}: {r.Detail}");

return results.All(r => r.Ok) ? 0 : 1;
