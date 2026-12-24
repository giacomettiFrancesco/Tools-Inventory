#requires -Version 7.6
<#
.SYNOPSIS
  Measures the requirements NFR-01 to NFR-03 and the duration of the import, and compares them with the last recorded
  results (NFR-05). The trials run one at a time: in parallel they would disturb each other.
.PARAMETER Save
  Records the results in docs/benchmark, unless they are worse. Without it, they stay in artifacts/benchmark.
.PARAMETER Accept
  With -Save, records them even if they are worse: only for a slowdown that has been explained and accepted.
#>
param([switch]$Save, [switch]$Accept)
$root = Split-Path $PSScriptRoot
Set-Location $root
Import-Module "$PSScriptRoot/checks.psm1" -Force
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build tests/Benchmarks -c Release -v q
if ($LASTEXITCODE) { exit 1 }
$folder = 'artifacts/benchmark'; $recorded = 'docs/benchmark'
$slower = @()
$failed = foreach ($trial in 'list', 'export', 'document', 'import', 'audit') {
  dotnet tests/Benchmarks/bin/Release/net10.0/ToolsInventory.Benchmarks.dll $trial $folder | Out-Host
  if ($LASTEXITCODE) { $trial; continue }
  if (Test-Path "$recorded/$trial.json") { $slower += Test-Benchmark (Get-Content "$recorded/$trial.json" -Raw | ConvertFrom-Json) (Get-Content "$folder/$trial.json" -Raw | ConvertFrom-Json) }
}
if ($failed) { "Over the limit: $($failed -join ', ')"; exit 1 }
if ($slower) { 'Slower than the last recorded results:'; $slower | ForEach-Object { "  $_" } }
if ($Save -and (-not $slower -or $Accept)) { Copy-Item "$folder/*.json" $recorded; "Recorded in $recorded." }
if ($slower -and -not $Accept) { exit 1 }
exit 0
