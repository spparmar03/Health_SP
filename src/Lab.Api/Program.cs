using Lab.Api;
using Lab.Health;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

// One Entra credential for the whole app (az login locally; no keys).
builder.Services.AddSingleton(_ => EnvironmentChecks.CreateCredential());
builder.Services.AddTransient<EnvironmentChecks>();
builder.Services.AddSearch();

// CORS only for the Vite dev server, only in Development. Origins come from appsettings.Development.json.
const string ViteDevCors = "ViteDev";
if (builder.Environment.IsDevelopment())
{
    var origins = builder.Configuration.GetSection("Cors:DevOrigins").Get<string[]>() ?? [];
    builder.Services.AddCors(o => o.AddPolicy(ViteDevCors, p => p.WithOrigins(origins).WithMethods("GET")));
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
    app.UseCors(ViteDevCors);

app.MapGet("/", () => "Lab.Api is running. Endpoints are added lab by lab.");

// Lab 0: the same four checks as tools/CheckEnv. Returns [{ name, ok, detail }].
app.MapGet("/api/health", async (EnvironmentChecks checks, CancellationToken ct) =>
    Results.Ok(await checks.RunAllAsync(ct)));

// Lab 1: semantic search over the ICD-10 codes. Returns [{ code, description, score }].
app.MapSearch();

app.Run();
