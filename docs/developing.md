# Developing

Run the commands from the repository root.

```powershell
dotnet test --project tests/AurorisNet.Umbraco.CultureFallback.Tests -c Release
dotnet pack src/AurorisNet.Umbraco.CultureFallback.csproj -c Release -o artifacts/packages
./tests/Test-Package.ps1 (Get-Item artifacts/packages/AurorisNet.Umbraco.CultureFallback.*.nupkg).FullName
```

The package test restores the candidate into an empty NuGet cache and runs the same tests against it. The HTTP cases install Umbraco with SQLite and use separate English and French domains, at the web root and under a virtual path.

## Release

To support a new Umbraco release, add it to `UmbracoReleases` in `Directory.Build.props` with `pwsh ../AurorisNet.Build/scripts/Add-UmbracoRelease.ps1 -Releases <release>`. Commit it once `pwsh tests/Test-UmbracoReleases.ps1 -Releases <release>` passes.

To publish, run **Actions → Release → Run workflow** on `main`. Use **dry-run** to verify versions and retain the packages as GitHub Actions artifacts. A publishing run creates the release tag, pushes the package to NuGet and creates the GitHub release. The package version follows the newest tested Umbraco release (`UmbracoMaximumVersion`) with a fourth component for this package's revision. The package depends on `UmbracoMinimumVersion` or any later Umbraco release, so a new Umbraco release does not need a package release before sites can restore.

Configure the NuGet trusted publishing policy for owner `auroris`, repository `AurorisNet.Umbraco.CultureFallback` and workflow `release.yml` before the first publishing run. See the [shared release guide](https://github.com/auroris/AurorisNet.Build/blob/main/docs/releasing.md#nugetorg-trusted-publishing).
