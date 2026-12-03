#Requires -Version 7.0
param([Parameter(Mandatory)][string] $Package)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Package
$id = 'AurorisNet.Umbraco.CultureFallback'
$archive = [IO.Compression.ZipFile]::OpenRead($file.FullName)
try {
    $spec = $archive.GetEntry("$id.nuspec")
    if (!$spec) { throw "$($file.Name) does not contain $id.nuspec." }
    $reader = [IO.StreamReader]::new($spec.Open())
    try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
} finally { $archive.Dispose() }
if ($metadata.id -cne $id) { throw "Unexpected package ID $($metadata.id)." }

# Exact source mapping and a new package cache make the website consume these package bytes.
$work = [IO.Directory]::CreateTempSubdirectory('culture-fallback-consumer-').FullName
try {
    $feed = [Security.SecurityElement]::Escape($file.DirectoryName)
    $config = Join-Path $work 'nuget.config'
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="$id" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config
    $project = Join-Path $PSScriptRoot "$id.Tests/$id.Tests.csproj"
    $build = Join-Path $work 'build'
    $options = @('--artifacts-path', $build, "-p:CultureFallbackPackageVersion=$($metadata.version)", '--disable-build-servers')
    dotnet restore $project @options --configfile $config --packages (Join-Path $work 'packages')
    if ($LASTEXITCODE -ne 0) { throw 'Consumer restore failed.' }
    dotnet build $project @options -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Consumer build failed.' }
    dotnet (Join-Path $build "bin/$id.Tests/release/$id.Tests.dll") --timeout 4m
    if ($LASTEXITCODE -ne 0) { throw 'Package tests failed.' }
} finally {
    if ([IO.Path]::GetDirectoryName($work) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
