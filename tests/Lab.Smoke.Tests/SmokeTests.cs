using Lab.Health;
using Microsoft.Extensions.Configuration;

namespace Lab.Smoke.Tests;

/// <summary>
/// Lab 0 smoke tests: one test per Azure service. They call the real services with your
/// `az login` sign-in (no keys), using the check code shared with tools/CheckEnv (src/Lab.Health).
/// Failure messages contain only the service name, a short reason and a hint. Never tokens.
/// </summary>
public class SmokeTests
{
    private static readonly Lazy<EnvironmentChecks> Checks = new(CreateChecks);

    [Fact]
    public async Task Chat_deployment_answers() =>
        AssertPassed(await Checks.Value.ChatAsync(),
            "Check AzureOpenAI:Endpoint and AzureOpenAI:ChatDeployment, and that `az login` uses your lab account.");

    [Fact]
    public async Task Embeddings_deployment_returns_a_vector() =>
        AssertPassed(await Checks.Value.EmbeddingsAsync(),
            "Check AzureOpenAI:Endpoint and AzureOpenAI:EmbeddingDeployment, and that `az login` uses your lab account.");

    [Fact]
    public async Task Postgres_is_reachable_and_has_pgvector() =>
        AssertPassed(await Checks.Value.PostgresAsync(),
            "Check Postgres:Host/Database/User, and that your network allows outbound port 5432.");

    [Fact]
    public async Task Search_service_lists_indexes() =>
        AssertPassed(await Checks.Value.SearchAsync(),
            "Check Search:Endpoint, and that the search service accepts Entra sign-in (RBAC) for your account.");

    private static void AssertPassed(CheckResult result, string hint) =>
        Assert.True(result.Ok, $"{result.Name} check failed: {result.Detail}. {hint}");

    private static EnvironmentChecks CreateChecks()
    {
        var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
        if (!File.Exists(settings))
            throw new InvalidOperationException(
                "appsettings.Local.json not found. Create it in tools/CheckEnv (or tests/Lab.Smoke.Tests) " +
                "from appsettings.Local.example.json, then rebuild.");

        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Local.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        return new EnvironmentChecks(config, EnvironmentChecks.CreateCredential());
    }
}
