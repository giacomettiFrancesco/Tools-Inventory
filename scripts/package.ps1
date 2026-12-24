#requires -Version 7.6
<#
.SYNOPSIS
  Builds the release: Setup with the application inside, sample answers, licences, SBOM and SHA-256 list (brief 8.2).
.PARAMETER PayloadOnly
  Stops after artifacts/payload.zip, which is what the Setup tests need.
#>
param([switch]$PayloadOnly)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:ContinuousIntegrationBuild = 'true' # The compiled files name the sources from the root of the repository, not from a folder of this computer.
Set-Location (Split-Path $PSScriptRoot)
Import-Module "$PSScriptRoot/checks.psm1", "$PSScriptRoot/release.psm1" -Force
$local = @($PWD.Path, $env:USERPROFILE, $env:COMPUTERNAME) | Where-Object { $_ }

$version = dotnet msbuild src/ToolsInventory.Setup/ToolsInventory.Setup.csproj -getProperty:Version
$stage = 'artifacts/stage'; $payload = 'artifacts/payload.zip'
Remove-Item $stage, $payload, artifacts/release -Recurse -Force -ErrorAction SilentlyContinue

foreach ($program in 'Web', 'Jobs') {
  $output = dotnet publish "src/ToolsInventory.$program" -c Release -o "$stage/$($program.ToLowerInvariant())" -v q
  if ($LASTEXITCODE) { $output | Select-String error; exit 1 }
}
# Only what a 64-bit Windows server loads: no debug files, no libraries for other systems.
Get-ChildItem $stage -Recurse -Filter *.pdb | Remove-Item
Get-ChildItem $stage -Recurse -Directory -Filter runtimes | Get-ChildItem -Directory | Where-Object Name -NotIn 'win', 'win-x64' | Remove-Item -Recurse
$problems = @(Test-PackageContent "$stage/web") + @(Test-PackageContent "$stage/jobs" ToolsInventory.Jobs.dll)
$problems += @(Test-LocalPaths $stage $local)
if ($problems) { $problems; exit 1 }

$root = (Resolve-Path $stage).Path
$files = [ordered]@{}
Get-ChildItem $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
  $files[[IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')] = (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant()
}
# What the program expects in the database: the names of the migrations, as they are written there.
$migrations = @(Get-ChildItem src/ToolsInventory.Infrastructure/Persistence/Migrations -Filter '*_*.cs' | Where-Object Name -NotLike '*.Designer.cs' | Sort-Object Name | ForEach-Object BaseName)
@{ version = $version; files = $files; migrations = $migrations } | ConvertTo-Json -Depth 4 | Set-Content "$stage/manifest.json" -Encoding utf8NoBOM
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($root, (Join-Path $PWD $payload), 'Optimal', $false)
"payload: $($files.Count) files, $([math]::Round((Get-Item $payload).Length / 1MB, 1)) MB, version $version"
if ($PayloadOnly) { exit 0 }

# Restored without options, so that the lock files stay valid: the options of the single file are in the project.
dotnet restore src/ToolsInventory.Setup -v q
$output = dotnet publish src/ToolsInventory.Setup -c Release -r win-x64 --no-restore -o artifacts/release -v q -p:PayloadFile="$(Join-Path $PWD $payload)"
if ($LASTEXITCODE) { $output | Select-String error; exit 1 }
Get-ChildItem artifacts/release -Exclude ToolsInventory.Setup.exe | Remove-Item -Recurse -Force
Copy-Item deploy/answers.example.json artifacts/release
dotnet tool restore | Out-Null
dotnet dotnet-CycloneDX ToolsInventory.slnx -o artifacts/release -fn sbom.json -F Json --exclude-dev --exclude-test-projects | Out-Null
if ($LASTEXITCODE) { 'The SBOM was not created.'; exit 1 }
$compiled = 'src/ToolsInventory.Setup/obj/Release/net10.0-windows/win-x64'
$shipped = Get-ShippedComponents @("$stage/web/ToolsInventory.Web.deps.json", "$stage/jobs/ToolsInventory.Jobs.deps.json", "$compiled/ToolsInventory.Setup.deps.json")
Limit-Sbom artifacts/release/sbom.json $shipped
Write-Notices artifacts/release/THIRD-PARTY-NOTICES.txt $shipped $PWD.Path
# Setup is compressed: what goes into it is looked at before.
New-Item -ItemType Directory -Force artifacts/look | Out-Null
Copy-Item "$compiled/ToolsInventory.Setup.dll", artifacts/release/sbom.json, artifacts/release/THIRD-PARTY-NOTICES.txt artifacts/look -Force
$problems = @(Test-LocalPaths artifacts/look $local); Remove-Item artifacts/look -Recurse -Force
if ($problems) { $problems; exit 1 }
"licences of $($shipped.Count) components"
Get-ChildItem artifacts/release -File | Sort-Object Name | ForEach-Object { "$((Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" } |
  Set-Content artifacts/release/SHA256SUMS -Encoding utf8NoBOM
Get-ChildItem artifacts/release | ForEach-Object { "$($_.Name): $([math]::Round($_.Length / 1MB, 2)) MB" }
exit 0
