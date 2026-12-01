# Contributing to PRISM

Thank you for contributing to **PRISM (Personal Research & Information Synthesis Manager)**.

## Development Setup

1. Install the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Restore, build, and run tests:
   ```powershell
   dotnet restore PRISM.sln
   dotnet build PRISM.sln -c Release
   dotnet test PRISM.sln -c Release
   ```

## Guidelines

- Keep changes focused and preserve existing interfaces and database compatibility.
- Never commit local SQLite databases (`App_Data/*.db`), user-uploaded files (`App_Data/Uploads/`), or API keys.
- Ensure all automated xUnit tests pass with zero warnings before submitting a pull request.
- Add unit/integration tests for any new document extractors, validation rules, search improvements, or Q&A behavior.
