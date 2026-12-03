# Developing

Run the commands from the repository root.

```powershell
dotnet test --project tests/AurorisNet.Umbraco.CultureFallback.Tests -c Release
dotnet pack src/AurorisNet.Umbraco.CultureFallback.csproj -c Release -o artifacts/packages
```
