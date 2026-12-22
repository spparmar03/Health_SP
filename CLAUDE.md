# CLAUDE.md

## Project
This is a training project for AI features in a US healthcare web app (synthetic data only).
Languages: C# (.NET 8) for backend and tests, React for the web UI. Do not introduce any other language.

## Rules
- Never put keys, tokens or passwords in code or files. Authenticate with DefaultAzureCredential.
- Read all settings from configuration (appsettings*.json and environment variables), never hard-code them.
- Use only the synthetic data in the data/ folder. Never use real patient data.
- Do not log full prompts or patient-like text; log short previews and IDs.
- Use my own database schema and search index prefix from the settings file.
- Ask before running any command that deletes files or changes Azure resources.

## Commands
```bash
az login                                      # sign in first (no keys)
dotnet restore                                # restore NuGet packages
dotnet build                                  # build the solution (Lab.sln)
dotnet run --project src/Lab.Api              # API at http://localhost:5080
dotnet test                                   # run all xUnit test projects
dotnet test tests/<Project>                   # run one test project
cd web && npm install && npm run dev          # React app at http://localhost:5173
```
Settings: copy `appsettings.Local.example.json` to `appsettings.Local.json` (git-ignored) next to it.
