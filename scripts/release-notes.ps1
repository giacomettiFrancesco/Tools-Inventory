#requires -Version 7.6
<#
.SYNOPSIS
  Writes artifacts/release-notes.md from the changelog. Stops if tag, version and changelog do not agree.
.PARAMETER Tag
  The tag that is being released, such as v0.27.0. Without it, the version of the sources.
#>
param([string]$Tag)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
Set-Location (Split-Path $PSScriptRoot)
Import-Module "$PSScriptRoot/release.psm1" -Force

$version = dotnet msbuild src/ToolsInventory.Setup/ToolsInventory.Setup.csproj -getProperty:Version
if ($LASTEXITCODE) { $version; exit 1 }
$notes = Get-ReleaseNotes $version ($Tag ? $Tag : "v$version") (Get-Content CHANGELOG.md -Raw) (Get-Content deploy/release-notes.md -Raw)
New-Item -ItemType Directory -Force artifacts | Out-Null
$notes | Set-Content artifacts/release-notes.md -Encoding utf8NoBOM -NoNewline
"notes of version $version"
exit 0
