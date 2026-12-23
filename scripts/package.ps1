#requires -Version 7.6
<#
.SYNOPSIS
  Builds the release: Setup with the application inside, sample answers, SBOM and SHA-256 list (brief 8.2).
.PARAMETER PayloadOnly
  Stops after artifacts/payload.zip, which is what the Setup tests need.
#>
param([switch]$PayloadOnly)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
Set-Location (Split-Path $PSScriptRoot)
Import-Module "$PSScriptRoot/checks.psm1" -Force

$version = dotnet msbuild src/ToolsInventory.Setup/ToolsInventory.Setup.csproj -getProperty:Version
$stage = 'artifacts/stage'; $payload = 'artifacts/payload.zip'
Remove-Item $stage, $payload, artifacts/release -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish src/ToolsInventory.Web -c Release -o "$stage/web" -v q | Out-Null
dotnet publish src/ToolsInventory.Jobs -c Release -o "$stage/jobs" -v q | Out-Null
# Only what a 64-bit Windows server loads: no debug files, no libraries for other systems.
Get-ChildItem $stage -Recurse -Filter *.pdb | Remove-Item
Get-ChildItem $stage -Recurse -Directory -Filter runtimes | Get-ChildItem -Directory | Where-Object Name -NotIn 'win', 'win-x64' | Remove-Item -Recurse
$problems = @(Test-PackageContent "$stage/web") + @(Test-PackageContent "$stage/jobs" ToolsInventory.Jobs.dll)
if ($problems) { $problems; exit 1 }

$root = (Resolve-Path $stage).Path
$files = [ordered]@{}
Get-ChildItem $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
  $files[[IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')] = (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant()
}
@{ version = $version; files = $files } | ConvertTo-Json -Depth 4 | Set-Content "$stage/manifest.json" -Encoding utf8NoBOM
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($root, (Join-Path $PWD $payload), 'Optimal', $false)
"payload: $($files.Count) files, $([math]::Round((Get-Item $payload).Length / 1MB, 1)) MB, version $version"
if ($PayloadOnly) { exit 0 }

dotnet publish src/ToolsInventory.Setup -c Release -r win-x64 --self-contained -o artifacts/release -v q `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:PayloadFile="$(Join-Path $PWD $payload)" | Out-Null
Get-ChildItem artifacts/release -Exclude ToolsInventory.Setup.exe | Remove-Item -Recurse -Force
Copy-Item deploy/answers.example.json artifacts/release
dotnet tool restore | Out-Null
dotnet dotnet-CycloneDX ToolsInventory.slnx -o artifacts/release -fn sbom.json -F Json --exclude-dev --exclude-test-projects | Out-Null
Get-ChildItem artifacts/release -File | Sort-Object Name | ForEach-Object { "$((Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" } |
  Set-Content artifacts/release/SHA256SUMS -Encoding utf8NoBOM
Get-ChildItem artifacts/release | ForEach-Object { "$($_.Name): $([math]::Round($_.Length / 1MB, 2)) MB" }
exit 0
